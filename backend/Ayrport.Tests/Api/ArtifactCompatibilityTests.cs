using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

public sealed partial class CreatorMarketPostgresTests
{
    // Categories describe one web release. Every action uses the same access and refund checks.
    [PostgresTheory]
    [InlineData("play", "game")]
    [InlineData("read", "story")]
    [InlineData("read", "poem")]
    [InlineData("view", "graphics")]
    [InlineData("listen", "music")]
    public async Task Artifact_access_follows_the_title_and_current_rights_across_actions(string action, string category)
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("studio", "owner", ("member", WorkspaceRole.Member));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        const GameAudience open = GameAudience.Public;
        var profile = new ArtifactProfile(action, [category], [], [], []);
        var id = await PlayableGames.SeedAsync(db, workspace, open, profile: profile);
        var title = db.Games.Local.Single();
        var release = title.ActiveReleaseId!.Value;
        var originalSha = db.GameReleases.Local.Single().Sha256;
        var app = people.Host("buyer");
        async Task<GameReadResult> Open(string? subject)
        {
            await db.SaveChangesAsync();
            await using var scope = app.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<GameReadService>().ReadToPlayAsync(id, subject);
        }

        var first = await Open(null);
        Assert.Equal(AccessDecision.Allowed, first.Decision);
        Assert.Equal(PublicationKinds.Game, first.Game!.Kind);
        var artifact = Assert.IsType<ArtifactCard>(first.Game.Artifact);
        Assert.Equal(action, artifact.Action);
        Assert.Equal(category, Assert.Single(artifact.Categories));
        title.Audience = GameAudience.Team;
        Assert.Equal(AccessDecision.NotFound, (await Open("buyer")).Decision);
        Assert.Equal(AccessDecision.Allowed, (await Open("member")).Decision);

        title.Audience = open;
        // Existing grants remain meaningful even when new sales would require additional previews.
        title.CreatorProduct = "ayrport";
        title.CreatorSale = true;
        title.CreatorPrice = 300;
        var guest = await Open(null);
        Assert.Null(guest.Game);
        Assert.Equal(AccessDecision.NotFound, guest.Decision);
        Assert.NotNull(guest.Unbought);
        var resource = $"title-{id:N}";
        bought.Add(resource);
        var licensed = await Open("buyer");
        Assert.Equal(AccessDecision.Allowed, licensed.Decision);
        Assert.Equal(release, licensed.Game!.Binding!.Version);
        Assert.Equal(resource, calls[^1].Body.GetProperty("resource").GetString());

        var reads = calls.Count;
        title.HiddenAt = DateTimeOffset.UtcNow;
        Assert.Equal(AccessDecision.NotFound, (await Open("buyer")).Decision);
        title.HiddenAt = null;
        title.IsPublished = false;
        Assert.Equal(AccessDecision.TitleOffline, (await Open("buyer")).Decision);
        title.IsPublished = true;
        people.Accounts.Publishing(workspace, grant => grant with { Suspended = true });
        Assert.Equal(AccessDecision.TitleOffline, (await Open("buyer")).Decision);
        Assert.Equal(reads, calls.Count);

        people.Accounts.Publish(workspace);
        Assert.Equal(release, (await Open("buyer")).Game!.Binding!.Version);
        bought.Remove(resource);
        var revoked = await Open("buyer");
        Assert.Null(revoked.Game);
        Assert.Equal(AccessDecision.NotFound, revoked.Decision);
        Assert.NotNull(revoked.Unbought);

        var current = await db.GameReleases.AsNoTracking().SingleAsync(r => r.GameId == id);
        Assert.Equal(release, current.Id);
        Assert.Equal(originalSha, current.Sha256);
        Assert.Equal(profile.ToJson(), ArtifactProfile.Read(current.ArtifactJson)?.ToJson());
        Assert.True(current.IsValidated);
    }
}
