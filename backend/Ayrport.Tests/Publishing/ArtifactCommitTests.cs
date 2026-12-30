using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Ayrport.Tests.Publishing;

public sealed class ArtifactCommitTests
{
    [PostgresFact]
    public async Task Intent_and_verified_manifest_must_agree_and_a_new_version_stays_inactive()
    {
        await using var database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        await using var db = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options);
        await db.Database.MigrateAsync();
        var title = await PlayableGames.SeedAsync(db, "studio", GameAudience.Public, published: false);
        var original = await db.Games.Select(g => g.ActiveReleaseId).SingleAsync();
        var committer = new ReleaseCommitter(db, new FakeEntitlements(), new FakeMemberships(),
            TimeProvider.System, NullLogger.Instance);
        var profile = ArtifactProfile.Read("""{"runtime":"web","entrypoint":"index.html","schemaVersion":3}""")!;
        var digest = new string('a', 64);
        var verified = new ProcessedPackage("index.html", digest,
            [new ProcessedFile("index.html", 24, digest), new ProcessedFile("ayrport-game.json", 65, digest)], 89)
        {
            Declarations = new PackageDeclarations(PublicationKinds.Game, [], null, Artifact: profile)
        };

        async Task<GameUploadRecord> StartAsync(int? schema)
        {
            var id = Guid.NewGuid();
            new GameUploadStore(db).Add(new NewUpload(id, title, "studio", "creator", 140, digest,
                $"input/{id:N}", DateTimeOffset.UtcNow, ReleaseSchema: schema));
            await db.SaveChangesAsync();
            Assert.True(await UploadTransitions.StartAsync(db, id, GameUploadStatus.Pending, null,
                DateTimeOffset.UtcNow, default));
            var row = await db.GameUploads.AsNoTracking().SingleAsync(u => u.Id == id);
            Assert.Equal(schema, row.ReleaseSchema);
            return row;
        }

        async Task CommitAsync(GameUploadRecord row, ProcessedPackage package, bool canActivate = true)
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await committer.CommitAsync(row, package, new Dictionary<string, long>(), $"releases/{row.Id:N}",
                new PublisherRights(null, canActivate), default);
            await transaction.CommitAsync();
        }

        var plain = await StartAsync(null);
        var requested = await StartAsync(3);
        await Assert.ThrowsAsync<PackageRejectedException>(() => CommitAsync(plain, verified));
        await Assert.ThrowsAsync<PackageRejectedException>(() =>
            CommitAsync(requested, verified with { Declarations = PackageDeclarations.Web }));
        await Assert.ThrowsAsync<InvalidDataException>(() => CommitAsync(requested, verified, canActivate: false));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CommitAsync(requested, verified with { ArchiveSha256 = new string('b', 64) }));
        Assert.Equal(1, await db.GameReleases.CountAsync());
        await CommitAsync(requested, verified);
        var release = await db.GameReleases.AsNoTracking().SingleAsync(r => r.Id == requested.Id);
        Assert.True(release.IsValidated);
        Assert.NotNull(release.InactiveSince);
        Assert.Equal(profile.ToJson(), ArtifactProfile.Read(release.ArtifactJson)!.ToJson());
        Assert.Equal(original, await db.Games.Select(g => g.ActiveReleaseId).SingleAsync());
        Assert.Equal(2, await db.ReleaseFiles.CountAsync(f => f.ReleaseId == requested.Id));
    }
}
