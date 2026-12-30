using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ayrport.Tests.Publishing;

public sealed class ArtifactReleasePostgresTests
{
    [PostgresFact]
    public async Task Only_the_verified_release_declaration_supplies_categories()
    {
        await using var database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        await using var db = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options);
        await db.Database.MigrateAsync();
        var title = await PlayableGames.SeedAsync(db, "studio", GameAudience.Public);
        var release = db.GameReleases.Local.Single();
        var catalog = from game in db.Games
                      join r in db.GameReleases on game.ActiveReleaseId equals r.Id
                      where game.Id == r.GameId && r.IsValidated && r.ArtifactJson != null
                          && EF.Functions.JsonContains(r.ArtifactJson, """{"categories":["music"]}""")
                      select new { game.Id, r.ArtifactJson };
        Assert.False(await catalog.AnyAsync());

        var profile = new ArtifactProfile("listen", ["music", "fiction"], ["progress"], ["harbor"],
            [new("dusk", "continue", "Dusk", 30, RouteId: "harbor")]);
        release.ArtifactJson = profile.ToJson();
        await db.SaveChangesAsync();
        var found = await catalog.SingleAsync();
        Assert.Equal(title, found.Id);
        Assert.Equal(profile.ToJson(), ArtifactProfile.Read(found.ArtifactJson)!.ToJson());

        static async Task RejectAsync(Task<int> update)
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => update);
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            Assert.Equal("CK_GameReleases_OneDeclaration", error.ConstraintName);
        }

        var row = db.GameReleases.Where(r => r.Id == release.Id);
        await RejectAsync(row.ExecuteUpdateAsync(s => s.SetProperty(r => r.NativeJson, "{}")));
        await RejectAsync(row.ExecuteUpdateAsync(s => s.SetProperty(r => r.StoryManifestJson, "{}")));
        await RejectAsync(row.ExecuteUpdateAsync(s => s.SetProperty(r => r.ArtifactJson, "[]")));

        Assert.Equal(1, await new RetentionRepository(db).RemoveBuildsAsync([title], DateTimeOffset.UtcNow, default));
        Assert.Null(await row.Select(r => r.ArtifactJson).SingleAsync());
        Assert.False(await catalog.AnyAsync());
    }
}
