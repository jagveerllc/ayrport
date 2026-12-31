using Ayrport.Application.Activity;
using Ayrport.Application.Sharing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using EmailReader = Jagveer.Platform.Runtime.Email.NotificationReader;

namespace Ayrport.Infrastructure.Database;

/// <summary>When a person last looked at their notifications, and until when they marked all of them read.</summary>
public sealed class NotificationStateRecord
{
    public required string Subject { get; set; }
    public DateTimeOffset SeenAt { get; set; }
    public DateTimeOffset ReadUpTo { get; set; }

    /// <summary>The emails so far cover what came up to here.</summary>
    public DateTimeOffset? MailedAt { get; set; }

    /// <summary>
    /// The workspaces whose titles they edited when they last had the app open: whom to ask Accounts about before an email.
    /// It gives no access to anything.
    /// </summary>
    public string[] Editing { get; set; } = [];
}

/// <summary>One entry that a person opened since they last marked all of them read.</summary>
public sealed class NotificationReadRecord
{
    public required string Subject { get; set; }

    /// <summary>The comment, upload, invitation, title or collection that the entry is about.</summary>
    public Guid ItemId { get; set; }

    /// <summary>A title that is hidden again later is unread again.</summary>
    public DateTimeOffset ReadAt { get; set; }
}

public sealed class NotificationStore(AyrportDbContext db, ProfileDirectory people, TimeProvider clock) : INotificationStore
{
    public async Task<IReadOnlyList<NotificationEvent>> ListAsync(NotificationReader reader,
        IReadOnlyCollection<string> kinds, bool unread, NotificationCursor? after, int take, CancellationToken ct)
    {
        var state = await StateAsync(reader.Subject, ct);
        var seen = await people.SeenByAsync(reader.Subject, ct);
        var found = new List<NotificationEvent>();
        foreach (var kind in kinds.Distinct())
        {
            var events = Happened(kind, reader, seen);
            if (unread) events = Unread(events, reader.Subject, state.ReadUpTo);
            if (after is { } last)
                events = events.Where(e => EF.Functions.LessThan(ValueTuple.Create(e.At, e.Id),
                    ValueTuple.Create(last.At, last.Id)));
            found.AddRange(await events.OrderByDescending(e => e.At).ThenByDescending(e => e.Id).Take(take).ToListAsync(ct));
        }
        // PostgreSQL orders an id by its bytes, which are those of its text.
        return [.. found.OrderByDescending(e => e.At).ThenByDescending(e => e.Id.ToString("N"), StringComparer.Ordinal)
            .Take(take).Select(e => e.At <= state.ReadUpTo ? e with { ReadAt = state.ReadUpTo } : e)];
    }

    public async Task<int> CountNewAsync(NotificationReader reader, int most, CancellationToken ct)
    {
        var state = await StateAsync(reader.Subject, ct);
        var editing = reader.Editing.Order(StringComparer.Ordinal).ToArray();
        if (!state.Editing.SequenceEqual(editing, StringComparer.Ordinal))
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "NotificationStates" ("Subject", "SeenAt", "ReadUpTo", "Editing")
                VALUES ({reader.Subject}, {DateTimeOffset.UnixEpoch}, {DateTimeOffset.UnixEpoch}, {editing})
                ON CONFLICT ("Subject") DO UPDATE SET "Editing" = EXCLUDED."Editing"
                """, ct);
        var since = state.SeenAt > state.ReadUpTo ? state.SeenAt : state.ReadUpTo;
        var seen = await people.SeenByAsync(reader.Subject, ct);
        var count = 0;
        foreach (var kind in NotificationKinds.All)
        {
            count += await Unread(Happened(kind, reader, seen), reader.Subject, since).Take(most - count).CountAsync(ct);
            if (count >= most) break;
        }
        return count;
    }

    public async Task SeeAsync(string subject, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "NotificationStates" ("Subject", "SeenAt", "ReadUpTo") VALUES ({subject}, {now}, {DateTimeOffset.UnixEpoch})
            ON CONFLICT ("Subject") DO UPDATE SET "SeenAt" = EXCLUDED."SeenAt"
            """, ct);
    }

    public async Task ReadAsync(string subject, IReadOnlyList<Guid>? ids, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (ids is null)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "NotificationStates" ("Subject", "SeenAt", "ReadUpTo") VALUES ({subject}, {now}, {now})
                ON CONFLICT ("Subject") DO UPDATE SET "ReadUpTo" = EXCLUDED."ReadUpTo"
                """, ct);
            await db.NotificationReads.Where(r => r.Subject == subject && r.ReadAt <= now).ExecuteDeleteAsync(ct);
            return;
        }
        // Only what exists, so that nobody fills the table with ids they made up.
        var items = ids.Distinct().ToArray();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "NotificationReads" ("Subject", "ItemId", "ReadAt")
            SELECT {subject}, item."Id", {now} FROM (
                SELECT "Id" FROM "WorkComments" WHERE "Id" = ANY({items})
                UNION SELECT "Id" FROM "WorkUploads" WHERE "Id" = ANY({items})
                UNION SELECT "Id" FROM "WorkShareInvitations" WHERE "Id" = ANY({items})
                UNION SELECT "Id" FROM "Works" WHERE "Id" = ANY({items})
                UNION SELECT "Id" FROM "Exhibitions" WHERE "Id" = ANY({items})) item
            ON CONFLICT ("Subject", "ItemId") DO UPDATE SET "ReadAt" = EXCLUDED."ReadAt"
            """, ct);
    }

    public async Task<IReadOnlyList<EmailReader>> ListUnseenAsync(DateTimeOffset after, DateTimeOffset until, CancellationToken ct)
    {
        var everyone = people.VisibleTo(null);
        var comments = from c in DiscussionStore.By(db, everyone)
                       join g in Open(everyone) on c.WorkId equals g.Id
                       where c.CreatedAt > after && c.CreatedAt <= until
                       select new { c.Id, At = c.CreatedAt, By = c.AuthorSubject, c.WorkId, c.ReplyToId, g.WorkspaceId };
        var asked = from i in db.WorkShareInvitations
                    join g in db.Works on i.WorkId equals g.Id
                    where i.Status == InvitationStatus.Pending && i.AskedAt > after && i.AskedAt <= until && g.RetiredAt == null
                    select new { i.Id, At = i.AskedAt!.Value, g.WorkspaceId };
        var news = (from c in comments
                    from s in db.NotificationStates.Where(s => new[] { c.WorkspaceId }.All(id => s.Editing.Contains(id)))
                    where s.Subject != c.By
                    select new { s.Subject, c.Id, c.At })
            .Concat(from c in comments
                    join p in db.Set<WorkComment>() on new { c.WorkId, Id = c.ReplyToId } equals new { p.WorkId, Id = (Guid?)p.Id }
                    where p.AuthorSubject != c.By
                    select new { Subject = p.AuthorSubject, c.Id, c.At })
            .Concat(from i in asked
                    from s in db.NotificationStates.Where(s => new[] { i.WorkspaceId }.All(id => s.Editing.Contains(id)))
                    select new { s.Subject, i.Id, i.At });
        return await (from n in news
                      join s in db.NotificationStates on n.Subject equals s.Subject
                      where n.At > s.ReadUpTo &&
                          !db.NotificationReads.Any(r => r.Subject == n.Subject && r.ItemId == n.Id && r.ReadAt >= n.At)
                      group n.At by new { s.Subject, s.SeenAt, s.MailedAt } into person
                      select new EmailReader(person.Key.Subject, person.Max(), person.Key.SeenAt, person.Key.MailedAt))
            .ToListAsync(ct);
    }

    public Task SetMailedAsync(string subject, DateTimeOffset to, CancellationToken ct) =>
        db.NotificationStates.Where(s => s.Subject == subject)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.MailedAt, to), ct);

    private async Task<NotificationStateRecord> StateAsync(string subject, CancellationToken ct) =>
        await db.NotificationStates.AsNoTracking().SingleOrDefaultAsync(s => s.Subject == subject, ct) ??
            new() { Subject = subject, SeenAt = DateTimeOffset.UnixEpoch, ReadUpTo = DateTimeOffset.UnixEpoch };

    /// <summary>The titles whose comments anyone with the address can read.</summary>
    private IQueryable<WorkRecord> Open(IQueryable<Profile> seen) =>
        db.Works.Where(g => g.IsPublished && g.HiddenAt == null && g.RetiredAt == null &&
            (g.Audience == WorkAudience.Public || g.Audience == WorkAudience.Unlisted) &&
            seen.Any(p => p.Id == g.WorkspaceId) &&
            !db.Set<DiscussionSetting>().Any(s => s.WorkId == g.Id && !s.Enabled));

    private static IQueryable<NotificationEvent> Unread(IQueryable<NotificationEvent> events, string subject,
        DateTimeOffset since) => events.Where(e => e.At > since && e.ReadAt == null);

    private IQueryable<NotificationEvent> Happened(string kind, NotificationReader reader, IQueryable<Profile> seen)
    {
        var (me, editing) = (reader.Subject, reader.Editing);
        var reads = db.NotificationReads.Where(r => r.Subject == me);
        var open = Open(seen);
        var comments = db.Set<WorkComment>();
        return kind switch
        {
            NotificationKinds.Comment =>
                from c in DiscussionStore.By(db, seen)
                join g in open on c.WorkId equals g.Id
                where editing.Contains(g.WorkspaceId) && c.AuthorSubject != me &&
                    !comments.Any(p => p.WorkId == c.WorkId && p.Id == c.ReplyToId && p.AuthorSubject == me)
                select new NotificationEvent
                {
                    Kind = kind, Id = c.Id, At = c.CreatedAt, Title = g.Title, WorkId = g.Id,
                    WorkspaceId = g.WorkspaceId, Body = c.Spoiler ? null : c.Body,
                    By = seen.Where(p => p.Sub == c.AuthorSubject).Select(p => p.Name ?? "@" + p.Handle).FirstOrDefault(),
                    ReadAt = reads.Where(r => r.ItemId == c.Id).Select(r => (DateTimeOffset?)r.ReadAt).FirstOrDefault()
                },
            NotificationKinds.Reply =>
                from c in DiscussionStore.By(db, seen)
                join g in open on c.WorkId equals g.Id
                where c.AuthorSubject != me &&
                    comments.Any(p => p.WorkId == c.WorkId && p.Id == c.ReplyToId && p.AuthorSubject == me)
                select new NotificationEvent
                {
                    Kind = kind, Id = c.Id, At = c.CreatedAt, Title = g.Title, WorkId = g.Id,
                    Body = c.Spoiler ? null : c.Body,
                    By = seen.Where(p => p.Sub == c.AuthorSubject).Select(p => p.Name ?? "@" + p.Handle).FirstOrDefault(),
                    ReadAt = reads.Where(r => r.ItemId == c.Id).Select(r => (DateTimeOffset?)r.ReadAt).FirstOrDefault()
                },
            NotificationKinds.Upload =>
                from u in db.WorkUploads
                join title in db.Works on u.WorkId equals title.Id into titles
                from g in titles.DefaultIfEmpty()
                where u.CreatedBySubject == me && u.FinishedAt != null && editing.Contains(u.WorkspaceId) &&
                    (g == null ? u.WorkId == null : g.RetiredAt == null)
                select new NotificationEvent
                {
                    Kind = kind, Id = u.Id, At = u.FinishedAt!.Value, Title = g == null ? "" : g.Title, WorkId = u.WorkId,
                    WorkspaceId = u.WorkspaceId, ErrorCode = u.ErrorCode, ErrorPlace = u.ErrorPlace, ErrorRule = u.ErrorRule,
                    ReadAt = reads.Where(r => r.ItemId == u.Id).Select(r => (DateTimeOffset?)r.ReadAt).FirstOrDefault()
                },
            NotificationKinds.InvitationAsked =>
                from i in db.WorkShareInvitations
                join g in db.Works on i.WorkId equals g.Id
                where i.Status == InvitationStatus.Pending && i.AskedAt != null && g.RetiredAt == null &&
                    editing.Contains(g.WorkspaceId)
                select new NotificationEvent
                {
                    Kind = kind, Id = i.Id, At = i.AskedAt!.Value, Title = g.Title, WorkId = g.Id,
                    WorkspaceId = g.WorkspaceId, By = i.Email,
                    ReadAt = reads.Where(r => r.ItemId == i.Id && r.ReadAt >= i.AskedAt)
                        .Select(r => (DateTimeOffset?)r.ReadAt).FirstOrDefault()
                },
            NotificationKinds.TitleHidden =>
                from g in db.Works
                where g.HiddenAt != null && g.RetiredAt == null && editing.Contains(g.WorkspaceId)
                select new NotificationEvent
                {
                    Kind = kind, Id = g.Id, At = g.HiddenAt!.Value, Title = g.Title, WorkId = g.Id,
                    WorkspaceId = g.WorkspaceId,
                    ReadAt = reads.Where(r => r.ItemId == g.Id && r.ReadAt >= g.HiddenAt)
                        .Select(r => (DateTimeOffset?)r.ReadAt).FirstOrDefault()
                },
            NotificationKinds.CommentHidden =>
                from c in comments
                join g in open on c.WorkId equals g.Id
                where c.AuthorSubject == me && c.State == "visible" && c.HiddenAt != null
                select new NotificationEvent
                {
                    Kind = kind, Id = c.Id, At = c.HiddenAt!.Value, Title = g.Title, WorkId = g.Id,
                    Body = c.Body,
                    ReadAt = reads.Where(r => r.ItemId == c.Id && r.ReadAt >= c.HiddenAt)
                        .Select(r => (DateTimeOffset?)r.ReadAt).FirstOrDefault()
                },
            NotificationKinds.CollectionHidden =>
                from c in db.Set<ExhibitionRecord>()
                where c.Owner == me && c.HiddenAt != null
                select new NotificationEvent
                {
                    Kind = kind, Id = c.Id, At = c.HiddenAt!.Value, Title = c.Title,
                    ReadAt = reads.Where(r => r.ItemId == c.Id && r.ReadAt >= c.HiddenAt)
                        .Select(r => (DateTimeOffset?)r.ReadAt).FirstOrDefault()
                },
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };
    }
}
