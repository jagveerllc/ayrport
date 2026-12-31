using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Tests.TestSupport;

/// <summary>A release with the files and records of its previews.</summary>
internal static class PreviewFixtures
{
    internal static void AddPreviews(AyrportDbContext db, GameReleaseRecord release, ArtifactProfile profile)
    {
        release.ArtifactJson = profile.ToJson();
        var files = profile.Previews.Select(p => new ProcessedFile($"previews/{p.Slug}/index.html", 5, new string('a', 64))).ToList();
        db.ReleaseFiles.AddRange(files.Select(f => new ReleaseFileRecord
        {
            ReleaseId = release.Id, Path = f.Path, Bytes = f.Bytes, Sha256 = f.Sha256
        }));
        var package = new ProcessedPackage("index.html", release.Sha256, files, files.Sum(f => f.Bytes));
        db.Set<ReleaseGameletRecord>().AddRange(new PackageDeclarations(profile).Samples.Select((d, i) =>
            ReleaseGameletRecord.From(release.Id, d, i, package)));
    }
}
