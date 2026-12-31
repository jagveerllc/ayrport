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
        var title = await PlayableWorks.SeedAsync(db, "studio", WorkAudience.Public);
        var release = db.WorkReleases.Local.Single();
        var catalog = from work in db.Works
                      join r in db.WorkReleases on work.ActiveReleaseId equals r.Id
                      where work.Id == r.WorkId && r.IsValidated && r.ArtifactJson != null
                          && EF.Functions.JsonContains(r.ArtifactJson, """{"categories":["music"]}""")
                      select new { work.Id, r.ArtifactJson };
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
            Assert.Equal("CK_WorkReleases_Declaration", error.ConstraintName);
        }

        var row = db.WorkReleases.Where(r => r.Id == release.Id);
        await RejectAsync(row.ExecuteUpdateAsync(s => s.SetProperty(r => r.ArtifactJson, "[]")));

        Assert.Equal(1, await new RetentionRepository(db).RemoveBuildsAsync([title], DateTimeOffset.UtcNow, default));
        Assert.Null(await row.Select(r => r.ArtifactJson).SingleAsync());
        Assert.False(await catalog.AnyAsync());
    }
}
