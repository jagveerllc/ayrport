using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Reports;

/// <summary>
/// Which exact version somebody decided about, in one line. The fingerprint covers everything in the file, and the previews of it
/// are those that anyone could open at that moment. Nothing of the work itself is in it.
/// </summary>
internal static class VersionEvidence
{
    public static async Task<IReadOnlyDictionary<Guid, string>> ReadAsync(AyrportDbContext db, Guid[] releases, CancellationToken ct)
    {
        if (releases.Length == 0) return new Dictionary<Guid, string>();
        var versions = await (from release in db.WorkReleases.AsNoTracking()
                              join title in db.Works on release.WorkId equals title.Id
                              where releases.Contains(release.Id) && release.IsValidated && title.ActiveReleaseId == release.Id
                              select new { release.Id, release.Version, release.Fingerprint, title.ContentAudience }).ToListAsync(ct);
        var previews = (await db.Previews.AsNoTracking().Where(p => releases.Contains(p.ReleaseId) && p.HiddenAt == null)
            .OrderBy(p => p.Name).Select(p => new { p.ReleaseId, p.Name }).ToListAsync(ct)).ToLookup(p => p.ReleaseId, p => p.Name);
        return versions.ToDictionary(v => v.Id, v => $"Version {v.Version} ({v.Id:D}) · {v.Fingerprint} · for: {v.ContentAudience} · " +
            $"previews: {string.Join(", ", previews[v.Id].DefaultIfEmpty("none"))}");
    }
}
