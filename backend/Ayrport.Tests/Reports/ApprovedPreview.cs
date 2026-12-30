using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Reports;

internal static class ApprovedPreview
{
    public static async Task<(Guid Release, Guid Slot, string Digest)> SeedAsync(AyrportDbContext db, Guid game)
    {
        var release = await db.GameReleases.SingleAsync(r => r.GameId == game);
        var profile = new ArtifactProfile("listen", ["music"], [], [],
            [new("intro", "clip", "The introduction", 18), new("draft", "clip", "Private revision", 10)]);
        release.ArtifactJson = profile.ToJson();
        var package = new ProcessedPackage("index.html", release.Sha256,
            [new("index.html", 10, new string('b', 64)), new("previews/intro/index.html", 5, new string('c', 64)),
             new("previews/draft/index.html", 8, new string('d', 64))], 23);
        db.ReleaseFiles.AddRange(package.Files.Skip(1).Select(f => new ReleaseFileRecord
        {
            ReleaseId = release.Id, Path = f.Path, Bytes = f.Bytes, Sha256 = f.Sha256
        }));
        var samples = new PackageDeclarations("game", [], null, profile).Samples
            .Select((s, i) => ReleaseGameletRecord.From(release.Id, s, i, package)).ToArray();
        db.Set<ReleaseGameletRecord>().AddRange(samples);
        var slot = new GameletRecord
        {
            Id = Guid.NewGuid(), GameId = game, Slot = 1, Slug = "intro", StateToken = Guid.NewGuid(),
            CreatedAt = release.CreatedAt
        };
        db.Gamelets.Add(slot);
        var revision = new GameletRevisionRecord
        {
            Id = Guid.NewGuid(), ReleaseId = release.Id, GameletId = slot.Id, Title = samples[0].Title,
            Objective = "", DurationSeconds = 18, Sha256 = samples[0].Sha256, CreatedAt = release.CreatedAt
        };
        db.GameletRevisions.Add(revision);
        await db.SaveChangesAsync();
        slot.ActiveRevisionId = revision.Id;
        await db.SaveChangesAsync();
        return (release.Id, slot.Id, revision.Sha256);
    }
}
