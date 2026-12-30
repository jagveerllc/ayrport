using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

public sealed partial class CreatorMarketPostgresTests
{
    // The five delivery paths all use this gate before opening content. Pin the decisions
    // independently of the individual players and their metadata and sample responses.
    [PostgresTheory]
    [InlineData("game", "games")]
    [InlineData("story", "stories")]
    [InlineData("poem", "poetry")]
    [InlineData("image", "graphics")]
    [InlineData("track", "music")]
    public async Task Legacy_artifact_access_follows_the_title_and_its_current_rights(string kind, string route)
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("studio", "owner", ("member", WorkspaceRole.Member));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        const GameAudience open = GameAudience.Public;
        var id = kind switch
        {
            "game" => await PlayableGames.SeedAsync(db, workspace, open),
            "story" => await PlayableGames.SeedAsync(db, workspace, open, story: WorkMetadata.Of(kind, "Kit")),
            "poem" => await PlayableGames.PoemAsync(db, workspace, open, "Signals", new() { Text = "Dusk\nThe last ferry" }),
            "image" => await PlayableGames.WorkAsync(db, workspace, open, kind, "Shore",
                NativeEdition.Create(new(), [new(Guid.NewGuid(), "Tower", null), new(Guid.NewGuid(), "Ferry", null)])),
            "track" => await PlayableGames.WorkAsync(db, workspace, open, kind, "Waves",
                NativeEdition.Create(new() { AudioId = Guid.NewGuid(), ClipAudioId = Guid.NewGuid() }, [], (45, []), (5, 10))),
            _ => throw new ArgumentException(nameof(kind))
        };
        var title = db.Games.Local.Single();
        var release = title.ActiveReleaseId!.Value;
        var original = db.GameReleases.Local.Single();
        var app = people.Host("buyer");
        async Task<GameReadResult> Open(string? subject)
        {
            await db.SaveChangesAsync();
            await using var scope = app.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<GameReadService>().ReadToPlayAsync(id, subject);
        }

        var first = await Open(null);
        Assert.Equal(AccessDecision.Allowed, first.Decision);
        Assert.Equal(kind, first.Game!.Kind);
        Assert.Equal(route, PublicationKinds.PagePath(first.Game.Kind));
        title.Audience = GameAudience.Team;
        Assert.Equal(AccessDecision.NotFound, (await Open("buyer")).Decision);
        Assert.Equal(AccessDecision.Allowed, (await Open("member")).Decision);

        title.Audience = open;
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
        Assert.Equal(original.Sha256, current.Sha256);
        Assert.Equal(original.NativeJson, current.NativeJson);
        Assert.True(current.IsValidated);
    }
}
