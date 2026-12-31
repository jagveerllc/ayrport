using Ayrport.Application.Previews;
using Ayrport.Application.WorkServices;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class PreviewStudioStore(AyrportDbContext db) : IPreviewStudio
{
    private async Task<Guid?> ActiveAsync(Guid workId, CancellationToken ct) =>
        await (from g in db.Works
               join b in db.WorkReleases on g.ActiveReleaseId equals b.Id
               where g.Id == workId && b.WorkId == workId && b.IsValidated && b.ArtifactJson != null
               select g.ActiveReleaseId).SingleOrDefaultAsync(ct);

    public async Task<PreviewList> ListAsync(Guid workId, CancellationToken ct)
    {
        var release = await ActiveAsync(workId, ct);
        var declarations = await db.Set<ReleasePreviewRecord>().AsNoTracking()
            .Where(d => d.ReleaseId == release && d.Mode != null).OrderBy(d => d.Position).ToListAsync(ct);
        var slots = await db.Previews.AsNoTracking().Where(t => t.WorkId == workId && t.RetiredAt == null)
            .OrderBy(t => t.Slot).ToListAsync(ct);
        var ids = slots.Select(t => t.Id).ToArray();
        var revisions = (await db.PreviewRevisions.AsNoTracking().Where(r => ids.Contains(r.PreviewId))
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).ToListAsync(ct))
            .ToLookup(r => r.PreviewId);
        var items = slots.Select(t => View(t, revisions[t.Id], release, declarations.Find(d => d.Slug == t.Slug))).ToArray();
        // A retired slot frees capacity, but its slug remains reserved. Only identify reserved names
        // currently declared by this title, never expose unrelated history.
        var declared = declarations.Select(d => d.Slug).ToArray();
        var retired = declared.Length > 0
            ? await db.Previews.AsNoTracking()
                .Where(t => t.WorkId == workId && t.RetiredAt != null && declared.Contains(t.Slug))
                .OrderBy(t => t.Slug).Select(t => t.Slug).ToArrayAsync(ct)
            : null;
        return new(PreviewStudioHandler.MaxPreviews, items, release, declarations.Select(d => d.Declaration()).ToArray(),
            retired is { Length: > 0 } ? retired : null);
    }

    private static bool Current(ReleasePreviewRecord? declaration, PreviewRevisionRecord revision) =>
        declaration?.Mode is not null && revision.ReleaseId == declaration.ReleaseId &&
        revision.Sha256 == declaration.Sha256;

    private static PreviewView View(PreviewRecord slot, IEnumerable<PreviewRevisionRecord> revisions,
        Guid? release, ReleasePreviewRecord? declaration) =>
        new(slot.Id, slot.WorkId, slot.Slug, slot.StateToken, slot.ActiveRevisionId,
            revisions.Select(r => new RevisionView(r.Id, r.Title, r.Objective, r.DurationSeconds,
                r.AchievementId, r.Sha256, r.CreatedAt, "project",
                Current(declaration, r) && declaration?.ReleaseId == release)).ToArray());

    public async Task<PreviewAnswer> SaveAsync(ChangePreview change, DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Lock the parent before checking its release, so a concurrent activation cannot swap in new metadata.
        var work = await db.Works.FromSqlInterpolated(
            $"SELECT *, xmin FROM \"Works\" WHERE \"Id\" = {change.WorkId} FOR NO KEY UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (work?.WorkspaceId != change.WorkspaceId || work.RetiredAt != null) return PreviewResult.Missing;
        if (work.HiddenAt != null) return PreviewResult.Held;
        var create = change.Action == PreviewChange.Create;
        var requested = change.Draft?.Slug;
        var slot = await db.Previews.SingleOrDefaultAsync(t => t.WorkId == change.WorkId &&
            (create ? t.Slug == requested : t.Id == change.PreviewId), ct);
        if (slot?.RetiredAt != null) return create ? PreviewResult.Conflict : PreviewResult.Missing;
        if (!create && slot is null) return PreviewResult.Missing;
        var slug = create ? requested! : slot!.Slug;
        var release = await ActiveAsync(work.Id, ct);
        var declaration = await db.Set<ReleasePreviewRecord>().AsNoTracking()
            .SingleOrDefaultAsync(d => d.ReleaseId == release && d.Slug == slug, ct);
        var versions = slot is null ? [] : await db.PreviewRevisions.AsNoTracking().Where(r => r.PreviewId == slot.Id)
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).ToListAsync(ct);
        if (change.Draft is { } draft)
        {
            if (draft.ReleaseId != release) return PreviewResult.Conflict;
            if (declaration?.Mode is null ||
                declaration.AchievementId is { } id &&
                !WorkAchievements.Parse(work.AchievementsJson).Any(a => a.Id == id))
                return PreviewResult.Invalid;
            if (slot != null && versions.FirstOrDefault() is { } last && Current(declaration, last))
                return new(PreviewResult.Ok, View(slot, versions, release, declaration));
        }
        if (create)
        {
            if (slot != null) return PreviewResult.Conflict;
            var occupied = await db.Previews.Where(t => t.WorkId == change.WorkId && t.RetiredAt == null)
                .Select(t => t.Slot).ToArrayAsync(ct);
            var next = Enumerable.Range(1, PreviewStudioHandler.MaxPreviews).Except(occupied).FirstOrDefault();
            if (next == 0) return PreviewResult.Limit;
            slot = new PreviewRecord
            {
                Id = Guid.NewGuid(), WorkId = change.WorkId, Slug = slug, Slot = next, CreatedAt = now
            };
            db.Previews.Add(slot);
        }
        else if (slot!.StateToken != change.StateToken) return PreviewResult.Conflict;

        var hadApprovedPreview = slot.ActiveRevisionId != null && declaration?.Mode != null;
        if (change.Draft != null && declaration != null)
        {
            var revision = new PreviewRevisionRecord
            {
                Id = Guid.NewGuid(), PreviewId = slot.Id, Title = declaration.Title, Objective = declaration.Objective,
                AchievementId = declaration.AchievementId, DurationSeconds = declaration.DurationSeconds,
                ReleaseId = release,
                Sha256 = declaration.Sha256, CreatedAt = now
            };
            db.PreviewRevisions.Add(revision);
            versions.Insert(0, revision);
        }
        else if (change.Action == PreviewChange.Publish)
        {
            if (change.RevisionId is { } id)
            {
                var revision = versions.Find(r => r.Id == id);
                if (revision is null) return PreviewResult.Missing;
                if (!work.IsPublished || work.Audience != WorkAudience.Public ||
                    !Current(declaration, revision))
                    return PreviewResult.Conflict;
                if (revision.AchievementId is { } award &&
                    !WorkAchievements.Parse(work.LiveAchievementsJson).Any(a => a.Id == award))
                    return PreviewResult.Invalid;
            }
            slot.ActiveRevisionId = change.RevisionId;
        }
        else
        {
            slot.ActiveRevisionId = null;
            slot.RetiredAt = now;
        }
        slot.StateToken = Guid.NewGuid();
        await db.SaveChangesAsync(ct);
        if (slot.RetiredAt != null)
            await db.PreviewRevisions.Where(r => r.PreviewId == slot.Id).ExecuteDeleteAsync(ct);
        // Keep withdrawal durable even if a client leaves as an approved preview is removed.
        if (work.CreatorSale && work.CreatorProduct is { } product &&
            work.ActiveReleaseId is { } activeRelease && slot.ActiveRevisionId is null &&
            change.Action is PreviewChange.Retire or PreviewChange.Publish &&
            hadApprovedPreview)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "CreatorWithdrawals" ("Product", "Title", "Release")
                VALUES ({product}, {work.Id}, {activeRelease})
                """, ct);
        await tx.CommitAsync(ct);
        return new(PreviewResult.Ok, View(slot, versions, release, declaration));
    }
}
