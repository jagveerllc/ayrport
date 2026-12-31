using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Discussion;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Accounts;
using Jagveer.Platform.Runtime.Database;
using Jagveer.Platform.Runtime.Profiles;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Each discussion belongs to a work across releases, previews and replays.</summary>
public sealed class DiscussionStore(AyrportDbContext db, ProfileDirectory people, TimeProvider clock,
    FoundingCatalogOptions? founding = null) : IDiscussionStats, IDiscussionStore
{
    private static readonly ListOrder<WorkComment> Newest = ListOrder<WorkComment>.ByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id);
    private static readonly ListOrder<WorkComment> Oldest = ListOrder<WorkComment>.By(c => c.CreatedAt).ThenBy(c => c.Id);

    private DbSet<WorkComment> Comments => db.Set<WorkComment>();
    private DbSet<CommentLike> Likes => db.Set<CommentLike>();
    private DbSet<DiscussionSetting> Settings => db.Set<DiscussionSetting>();

    /// <summary>
    /// What someone sees who sees these authors: nothing that the title's creator or a moderator hid.
    /// </summary>
    internal static IQueryable<WorkComment> By(AyrportDbContext db, IQueryable<Profile> authors) => db.Set<WorkComment>()
        .AsNoTracking().Where(c => c.State == "visible" && c.HiddenAt == null && authors.Any(p => p.Sub == c.AuthorSubject));

    public async Task<IReadOnlyDictionary<Guid, DiscussionCount>> GetAsync(
        IReadOnlyCollection<Guid> workIds, string? viewer, CancellationToken ct) =>
        founding?.Enabled == true ? workIds.Distinct().ToDictionary(id => id, _ => new DiscussionCount(0, false))
            : await CountAsync(workIds, By(db, await people.SeenByAsync(viewer, ct)), ct);

    private async Task<Dictionary<Guid, DiscussionCount>> CountAsync(IReadOnlyCollection<Guid> workIds,
        IQueryable<WorkComment> shown, CancellationToken ct)
    {
        var ids = workIds.Distinct().ToArray();
        var off = (await Settings.AsNoTracking().Where(s => ids.Contains(s.WorkId) && !s.Enabled)
            .Select(s => s.WorkId).ToListAsync(ct)).ToHashSet();
        var totals = await shown.Where(c => ids.Contains(c.WorkId))
            .GroupBy(c => c.WorkId).Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        return ids.ToDictionary(id => id, id => off.Contains(id)
            ? new DiscussionCount(0, false) : new DiscussionCount(totals.GetValueOrDefault(id), true));
    }

    public async Task<DiscussionResult> ListAsync(ReadCommentsQuery query, bool canManage, CancellationToken ct)
    {
        if (founding?.Enabled == true) return DiscussionResult.Ok(new CommentPage([], null, 0, false, false));
        var work = query.WorkId;
        var subject = query.Subject;
        // Who runs the title also sees the comments of people they blocked: everyone else does, and only they can hide them.
        var authors = canManage ? people.VisibleTo(null) : await people.SeenByAsync(subject, ct);
        var shown = By(db, authors);
        var state = (await CountAsync([work], shown, ct))[work];
        if (!state.Enabled) return DiscussionResult.Ok(new CommentPage([], null, 0, false, canManage));

        var all = Comments.AsNoTracking().Where(c => c.WorkId == work);
        var rows = all.Where(c => c.RootId == query.RootId);
        if (query.RootId is { } root && !await all.AnyAsync(c => c.Id == root && c.RootId == null, ct))
            return DiscussionOutcome.Missing;
        // The author sees what a moderator hid, and the creator what they hid themselves.
        var seen = all.Where(c => shown.Any(s => s.WorkId == work && s.Id == c.Id) || canManage && c.State == "hidden" ||
            c.State == "visible" && subject != null && c.AuthorSubject == subject);
        rows = rows.Where(c => seen.Any(s => s.Id == c.Id) || c.RootId == null && seen.Any(r => r.RootId == c.Id));
        var page = await (query.RootId == null ? Newest : Oldest).PageAsync(rows, c => c.Id, query.Cursor, query.Limit, ct);
        var views = await Views(all.Where(c => page.Items.Contains(c.Id)), subject, authors).ToDictionaryAsync(c => c.Id, ct);
        return DiscussionResult.Ok(new CommentPage([.. page.Items.Where(views.ContainsKey).Select(id => views[id])], page.NextCursor,
            state.Comments, true, canManage));
    }

    private IQueryable<CommentView> Views(IQueryable<WorkComment> rows, string? subject, IQueryable<Profile> authors)
    {
        var comments = By(db, authors);
        // The person sees their own comment, also after a moderator hid them.
        var named = db.Set<Profile>().Where(p => p.Sub == subject || authors.Any(a => a.Id == p.Id));
        return
        from c in rows
        let mine = subject != null && c.AuthorSubject == subject
        let shown = comments.Any(s => s.WorkId == c.WorkId && s.Id == c.Id)
        let readable = shown || mine && c.State == "visible"
        select new CommentView(c.Id, c.RootId, c.ReplyToId,
            (from parent in comments
             join p in named on parent.AuthorSubject equals p.Sub
             where readable && parent.WorkId == c.WorkId && parent.Id == c.ReplyToId
             select new ProfileSummary(p.Id, p.Kind, p.Handle, p.Name, p.Picture)).FirstOrDefault(),
            named.Where(p => readable && p.Sub == c.AuthorSubject)
                .Select(p => new ProfileSummary(p.Id, p.Kind, p.Handle, p.Name, p.Picture)).FirstOrDefault(),
            mine, c.CreatedAt, readable ? c.Body : null, readable ? c.State : c.State == "visible" ? "hidden" : c.State,
            c.RootId != null ? 0 : comments.Count(r => r.WorkId == c.WorkId && r.RootId == c.Id),
            !readable ? 0 : Likes.Count(l => l.WorkId == c.WorkId && l.CommentId == c.Id),
            subject == null ? null : readable && Likes.Any(l => l.WorkId == c.WorkId && l.CommentId == c.Id &&
                l.Subject == subject),
            readable && c.Spoiler, readable && mine, readable && !shown);
    }

    // The lock keeps a cross-replica write from crossing a takedown, switch of audience, or discussion toggle.
    private Task<WorkRecord?> LockAsync(Guid work, CancellationToken ct) => db.Works
        .FromSqlInterpolated($"SELECT *, xmin FROM \"Works\" WHERE \"Id\" = {work} FOR NO KEY UPDATE")
        .AsNoTracking().SingleOrDefaultAsync(ct);

    public async Task<DiscussionResult> WriteAsync(Guid workId, string subject, CommentAction action,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await LockAsync(workId, ct) is not { IsPublished: true,
            Audience: WorkAudience.Public or WorkAudience.Unlisted, HiddenAt: null, RetiredAt: null, ActiveReleaseId: not null })
            return DiscussionOutcome.Missing;
        var settings = await Settings.SingleOrDefaultAsync(s => s.WorkId == workId, ct);
        if (action is EnableDiscussion toggle)
        {
            if (settings == null) Settings.Add(new DiscussionSetting { WorkId = workId, Enabled = toggle.Enabled!.Value });
            else settings.Enabled = toggle.Enabled!.Value;
        }
        else if (settings?.Enabled == false && action is not (WithdrawComment or HideComment))
            return DiscussionOutcome.Disabled;

        var now = clock.GetUtcNow();
        var work = Comments.Where(c => c.WorkId == workId);
        var authors = await people.SeenByAsync(subject, ct);
        var shown = By(db, authors);
        var result = DiscussionResult.Ok();
        if (action is PostComment post)
        {
            // A per-subject lock makes rate and deduplication checks apply across works and API replicas.
            await WorkServiceLocks.TakeAsync(db, "comment:" + SecretTokens.Hash(subject), ct);
            var prior = await work.AsNoTracking().SingleOrDefaultAsync(c => c.AuthorSubject == subject &&
                c.ClientRequestId == post.ClientRequestId, ct);
            if (prior != null)
            {
                if (prior.Body != post.Text || prior.ReplyToId != post.ReplyToId || prior.State != "visible" ||
                    prior.Spoiler != post.Spoiler)
                    return DiscussionOutcome.Conflict;
                return DiscussionResult.Ok(await Views(work.Where(c => c.Id == prior.Id), subject, authors).SingleAsync(ct));
            }
            var since = now.AddMinutes(-1);
            var recent = Comments.Where(c => c.AuthorSubject == subject && c.CreatedAt > since);
            var key = SecretTokens.Hash("withdrawal:" + subject);
            var withdrawn = await db.Database.SqlQuery<int>($"""
                SELECT COUNT(*)::int AS "Value" FROM "WithdrawnPostLimits" WHERE "RateKey" = {key} AND "CreatedAt" > {since}
                """).SingleAsync(ct);
            if (withdrawn + await recent.CountAsync(ct) >= 5) return DiscussionOutcome.Throttled;
            if (await recent.AnyAsync(c => c.WorkId == workId && c.Body == post.Text && c.ReplyToId == post.ReplyToId, ct))
                return DiscussionOutcome.Conflict;
            Guid? root = null;
            if (post.ReplyToId is { } target)
            {
                var parent = await shown.SingleOrDefaultAsync(c => c.WorkId == workId && c.Id == target, ct);
                if (parent == null) return DiscussionOutcome.Missing;
                root = parent.RootId ?? parent.Id;
            }
            var id = Guid.NewGuid();
            Comments.Add(new WorkComment { WorkId = workId, Id = id, AuthorSubject = subject,
                ClientRequestId = post.ClientRequestId, Body = post.Text, State = "visible", CreatedAt = now,
                RootId = root, ReplyToId = post.ReplyToId, Spoiler = post.Spoiler });
            await db.SaveChangesAsync(ct);
            result = new DiscussionResult(DiscussionOutcome.Created,
                await Views(work.Where(c => c.Id == id), subject, authors).SingleAsync(ct));
        }
        else if (action is LikeComment like)
        {
            if (!await shown.AnyAsync(c => c.WorkId == workId && c.Id == like.Id, ct))
                return DiscussionOutcome.Missing;
            var votes = Likes.Where(l => l.WorkId == workId && l.CommentId == like.Id);
            if (like.Liked)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "CommentLikes" ("WorkId", "CommentId", "Subject")
                    VALUES ({workId}, {like.Id}, {subject}) ON CONFLICT DO NOTHING
                    """, ct);
            else await votes.Where(l => l.Subject == subject).ExecuteDeleteAsync(ct);
            result = DiscussionResult.Ok(new WorkLikeView(like.Liked, await votes.CountAsync(ct)));
        }
        else if (action is WithdrawComment withdraw)
        {
            await WorkServiceLocks.TakeAsync(db, "comment:" + SecretTokens.Hash(subject), ct);
            var row = await work.SingleOrDefaultAsync(c => c.Id == withdraw.Id && c.AuthorSubject == subject, ct);
            if (row == null) return DiscussionOutcome.Missing;
            // Keep only the charge against this minute's posting limit, detached from the removed comment.
            if (row.CreatedAt > now.AddMinutes(-1))
            {
                var key = SecretTokens.Hash("withdrawal:" + subject);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "WithdrawnPostLimits" ("RateKey", "CreatedAt") VALUES ({key}, {row.CreatedAt})
                    """, ct);
            }
            row.State = "withdrawn";
            row.Body = row.AuthorSubject = null;
            row.ClientRequestId = null;
            await Likes.Where(l => l.WorkId == workId && l.CommentId == row.Id).ExecuteDeleteAsync(ct);
        }
        else if (action is HideComment hide)
        {
            var row = await work.SingleOrDefaultAsync(c => c.Id == hide.Id, ct);
            if (row == null || row.State is not ("visible" or "hidden")) return DiscussionOutcome.Missing;
            row.State = hide.Hidden!.Value ? "hidden" : "visible";
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }
}
