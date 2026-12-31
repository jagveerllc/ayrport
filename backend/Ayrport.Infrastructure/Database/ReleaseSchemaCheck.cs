using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Comes after the migrations. An upgrade of an installation that still has titles from before release schema 3 stops here,
/// with the earlier version running, because nobody would find or open these titles any more.
/// </summary>
public static class ReleaseSchemaCheck
{
    public static async Task RequireAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AyrportDbContext>();
        if (await db.GameReleases.AnyAsync(r => r.IsValidated && r.ArtifactJson == null &&
                db.Games.Any(g => g.Id == r.GameId && g.RetiredAt == null), ct))
            throw new InvalidOperationException(
                "This database has titles from before release schema 3, which this version can't show or play. " +
                "Follow \"Cutover\" in docs/artifact-api.md before you upgrade.");
    }
}
