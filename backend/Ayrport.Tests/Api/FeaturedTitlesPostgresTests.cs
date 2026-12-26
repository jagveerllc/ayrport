using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>The titles that an operator chooses for the first page.</summary>
public sealed class FeaturedTitlesPostgresTests
{
    private const string Operator = "operator";

    [PostgresFact]
    public async Task Only_an_operator_chooses_and_the_lists_show_what_the_catalog_does()
    {
        await using var people = await StartAsync();
        using var chooser = people.As(Operator);
        using var editor = people.As("editor");
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("works", "editor");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var story = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, story: Story);
        await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Not chosen");
        await PlayableGames.PictureAsync(db, game);
        await PlayableGames.PictureAsync(db, story);

        Assert.False(await FeaturedAsync(chooser, $"/api/games/{game}"));
        foreach (var other in new[] { editor, guest })
        {
            Assert.Null(await FeaturedAsync(other, $"/api/games/{game}"));
            var refused = (await other.PutAsync($"/api/games/{game}/featured", null)).StatusCode;
            Assert.Equal(other == editor ? HttpStatusCode.NotFound : HttpStatusCode.Unauthorized, refused);
        }
        foreach (var id in new[] { game, story })
            Assert.Equal(HttpStatusCode.NoContent, (await chooser.PutAsync($"/api/games/{id}/featured", null)).StatusCode);
        Assert.True(await FeaturedAsync(chooser, $"/api/games/{game}"));
        Assert.True(await FeaturedAsync(chooser, $"/api/stories/{story}"));
        Assert.Equal([game], await ListAsync(guest, "games"));
        Assert.Equal([story], await ListAsync(guest, "stories"));

        // A hidden title is in no list, and comes back chosen.
        await db.Games.Where(g => g.Id == game).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Empty(await ListAsync(guest, "games"));
        await db.Games.Where(g => g.Id == game).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, (DateTimeOffset?)null));
        Assert.Equal([game], await ListAsync(guest, "games"));

        Assert.Equal(HttpStatusCode.NoContent, (await chooser.DeleteAsync($"/api/games/{game}/featured")).StatusCode);
        Assert.Empty(await ListAsync(guest, "games"));
    }

    [PostgresFact]
    public async Task A_title_needs_a_picture_and_everyone_as_its_audience()
    {
        await using var people = await StartAsync();
        using var chooser = people.As(Operator);
        var workspace = people.Accounts.Team("works", "editor", (Operator, WorkspaceRole.Member));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var bare = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var team = await PlayableGames.SeedAsync(db, workspace, GameAudience.Team);
        var unlisted = await PlayableGames.SeedAsync(db, workspace, GameAudience.Unlisted);
        var mature = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public,
            rating: new(ContentRating.Mature, "Family bereavement"));
        foreach (var id in new[] { team, unlisted, mature }) await PlayableGames.PictureAsync(db, id);

        foreach (var id in new[] { bare, team, unlisted, mature })
        {
            using var refused = await chooser.PutAsync($"/api/games/{id}/featured", null);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("not-featurable", problem.GetProperty("code").GetString());
        }
        Assert.Equal(HttpStatusCode.NotFound,
            (await chooser.PutAsync($"/api/games/{Guid.NewGuid()}/featured", null)).StatusCode);
        Assert.False(await db.Games.AnyAsync(g => g.IsFeatured));
    }

    private static StoryMetadata Story => new() { Author = "Ada", Language = "en", Minutes = 5 };

    private static async Task<bool?> FeaturedAsync(HttpClient client, string path) =>
        (await client.GetFromJsonAsync<GameCardView>(path))!.Featured;

    private static async Task<IEnumerable<Guid>> ListAsync(HttpClient client, string kind) =>
        (await client.GetFromJsonAsync<ListPage<GameCardView>>($"/api/{kind}?featured=true"))!.Items.Select(card => card.Id);

    private static Task<TeamPeople> StartAsync() =>
        TeamPeople.CreateAsync((connection, subject, claims) => new AyrportApiFactory(new()
        {
            ["ConnectionStrings:Database"] = connection, ["Stories:Reading"] = "true", ["Stories:Discovery"] = "true",
            ["Operator:Subjects:0"] = Operator
        }, configure: builder => builder.UseTestSubject(subject, claims)));
}
