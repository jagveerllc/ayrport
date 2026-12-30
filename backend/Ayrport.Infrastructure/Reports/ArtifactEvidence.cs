using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Reports;

/// <summary>Evidence references only. Never read source, paths, media or a pending revision into a case.</summary>
internal static class ArtifactEvidence
{
    internal sealed record Approved(Guid ReleaseId, int Slot, Guid Revision, string Mode, string Digest);

    // A published slot alone isn't enough. Its revision must still match the active release and verified bytes.
    internal static async Task<ILookup<Guid, Approved>> ApprovedAsync(AyrportDbContext db, Guid[] releases,
        CancellationToken ct)
    {
        var live = await (
            from title in db.Games.AsNoTracking()
            join release in db.GameReleases on title.ActiveReleaseId equals release.Id
            join slot in db.Gamelets on title.Id equals slot.GameId
            join revision in db.GameletRevisions on slot.ActiveRevisionId equals revision.Id
            join declaration in db.Set<ReleaseGameletRecord>()
                on new { ReleaseId = release.Id, slot.Slug } equals new { declaration.ReleaseId, declaration.Slug }
            where releases.Contains(release.Id) && title.IsPublished && title.HiddenAt == null &&
                  title.RetiredAt == null && title.Audience == GameAudience.Public &&
                  release.GameId == title.Id && release.IsValidated && release.ArtifactJson != null &&
                  slot.RetiredAt == null && revision.GameletId == slot.Id && revision.ReleaseId == release.Id &&
                  declaration.Mode != null && revision.Sha256 == declaration.Sha256 &&
                  db.ReleaseFiles.Any(f => f.ReleaseId == release.Id && f.Bytes > 0 &&
                      f.Path == "previews/" + slot.Slug + "/index.html")
            orderby release.Id, slot.Slot
            select new Approved(release.Id, slot.Slot, revision.Id, declaration.Mode!, revision.Sha256)
        ).ToListAsync(ct);
        return live.ToLookup(row => row.ReleaseId);
    }

    // At most twenty numbered slots, including their complete digests, fit in an Administration cell.
    internal static string Describe(Guid release, string rating, IEnumerable<Approved> approved) =>
        $"Release {release:D} · {rating} · approved previews (SHA-256) " +
        string.Join(", ", approved.Select(s => $"#{s.Slot} {s.Mode} {s.Digest}").DefaultIfEmpty("none"));
}
