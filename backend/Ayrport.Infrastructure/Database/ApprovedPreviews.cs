using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Accounts approved a specific immutable package, including its preview inventory. The caller has just
/// changed the active pointer under the title lock and must roll back on failure. Older revisions are kept
/// for audit, but never reused by slug alone. All writes share the caller's transaction.
/// </summary>
internal static class ApprovedPreviews
{
    internal static async Task<bool> ApplyAsync(AyrportDbContext db, Guid workId, Guid releaseId,
        DateTimeOffset now, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Activation requires a transaction.");
        var json = await (from g in db.Works.AsNoTracking()
            join r in db.WorkReleases on g.ActiveReleaseId equals r.Id
            where g.Id == workId && g.CreatorSale && g.HiddenAt == null && g.RetiredAt == null &&
                  r.WorkId == workId && r.Id == releaseId && r.IsValidated
            select r.ArtifactJson).SingleOrDefaultAsync(ct);
        if (ArtifactProfile.Read(json) is not { } profile) return false;
        var declarations = await db.Set<ReleasePreviewRecord>().AsNoTracking()
            .Where(d => d.ReleaseId == releaseId).OrderBy(d => d.Position).ToListAsync(ct);
        if (declarations.Count != profile.Previews.Count || !declarations.Zip(profile.Previews).All(pair =>
                pair.First.Slug == pair.Second.Slug && pair.First.Mode == pair.Second.Mode &&
                pair.First.RouteId == pair.Second.RouteId)) return false;

        var slots = await db.Previews.Where(s => s.WorkId == workId && (s.RetiredAt == null ||
            db.Set<ReleasePreviewRecord>().Any(d => d.ReleaseId == releaseId && d.Slug == s.Slug)))
            .ToDictionaryAsync(s => s.Slug, ct);
        if (slots.Values.Any(s => s.RetiredAt != null)) return false;
        var remaining = new Queue<int>(Enumerable.Range(1, PreviewDeclaration.MaxCount)
            .Except(slots.Values.Select(s => s.Slot)));
        if (remaining.Count < declarations.Count(d => !slots.ContainsKey(d.Slug))) return false;

        foreach (var slot in slots.Values)
        {
            slot.ActiveRevisionId = null;
            slot.StateToken = Guid.NewGuid();
        }
        foreach (var declaration in declarations.Where(d => !slots.ContainsKey(d.Slug)))
        {
            var slot = new PreviewRecord
            {
                Id = Guid.NewGuid(), WorkId = workId, Slug = declaration.Slug, Slot = remaining.Dequeue(),
                StateToken = Guid.NewGuid(), CreatedAt = now
            };
            db.Previews.Add(slot);
            slots.Add(slot.Slug, slot);
        }
        // A revision references its parent slot and an active slot references its revision.
        await db.SaveChangesAsync(ct);
        foreach (var declaration in declarations)
        {
            var slot = slots[declaration.Slug];
            var revision = new PreviewRevisionRecord
            {
                Id = Guid.NewGuid(), PreviewId = slot.Id, ReleaseId = releaseId, Title = declaration.Title,
                Objective = declaration.Objective, DurationSeconds = declaration.DurationSeconds,
                AchievementId = declaration.AchievementId, Sha256 = declaration.Sha256, CreatedAt = now
            };
            db.PreviewRevisions.Add(revision);
            slot.ActiveRevisionId = revision.Id;
        }
        await db.SaveChangesAsync(ct);
        return true;
    }
}
