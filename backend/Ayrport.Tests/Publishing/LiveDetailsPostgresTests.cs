using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Common;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using static Ayrport.Tests.Media.GameMediaApi;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Publishing;

/// <summary>Public listings and their player-visible details through the API on PostgreSQL.</summary>
public sealed class LiveDetailsPostgresTests
{
    private static async Task<string> VersionAsync(GameMediaApi api, string path, string subject = Owner)
    {
        using var response = await api.GetAsync(path, subject);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("stateToken").GetString()!;
    }

    [PostgresFact]
    public async Task A_stale_edit_cannot_restore_team_access_or_overwrite_the_listing()
    {
        await using var api = await StartAsync();
        var id = await api.CreateGameAsync(GameAudience.Team, published: true);
        var studio = $"/api/workspaces/{api.WorkspaceId}/games/{id}";
        const string editor = "second-publisher";
        api.Accounts.Join(api.WorkspaceId, editor, WorkspaceRole.Member);

        var first = await VersionAsync(api, studio);
        var second = await VersionAsync(api, studio, editor);
        using var restricted = await api.SendAsync(HttpMethod.Put, studio, Owner, JsonContent.Create(new
            { title = "Invited guests", description = "Invite only", audience = "People", stateToken = first }));
        Assert.Equal(HttpStatusCode.OK, restricted.StatusCode);
        var current = (await restricted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("stateToken").GetString();
        Assert.NotEqual(second, current);
        Assert.Equal(current, await VersionAsync(api, studio, editor));

        Task<HttpResponseMessage> Save(string? stateToken) =>
            api.SendAsync(HttpMethod.Put, studio, editor, JsonContent.Create(new
                { title = "Renamed", description = "A test game", audience = "Team", stateToken }));
        foreach (var token in new[] { second, null })
        {
            using var stale = await Save(token);
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            var problem = await stale.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("game-conflict", problem.GetProperty("code").GetString());
        }
        var game = await api.GameAsync(id);
        Assert.Equal(("Invited guests", GameAudience.People, true), (game.Title, game.Audience, game.IsPublished));

        // A token is never permission. A former member must not learn whether the version matches.
        api.Accounts.Leave(api.WorkspaceId, editor);
        using var denied = await Save(current);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using var hidden = await Save(second);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(GameAudience.People, (await api.GameAsync(id)).Audience);
    }

    [PostgresFact]
    public async Task A_direct_edit_updates_the_live_page_and_catalog_in_one_revision()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Public, published: true);
        var studio = $"/api/workspaces/{api.WorkspaceId}/games/{gameId}";

        using (var edit = await api.SendAsync(HttpMethod.Put, studio, Owner, JsonContent.Create(new
               {
                   stateToken = await VersionAsync(api, studio),
                   title = "Moonlit Run", description = "Run under the moons.", audience = "Public",
                   labels = new { genre = "platformer" }, controls = "  Arrow keys move.\nSpace jumps. ",
                   inputDevices = new[] { "touch", "keyboard" }, mobileFriendly = true, displayMode = "standard",
                   supportUrl = "https://ko-fi.com/moonlit", color = "#FFB224"
               })))
        {
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
            var view = await edit.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal((2, 2), (view.GetProperty("metadataRevision").GetInt32(),
                view.GetProperty("liveMetadataRevision").GetInt32()));
            Assert.Equal(("Arrow keys move.\nSpace jumps.", "standard"),
                (view.GetProperty("controls").GetString(), view.GetProperty("displayMode").GetString()));
        }

        var live = await DetailsAsync(api, gameId, null);
        Assert.Equal(("https://ko-fi.com/moonlit", "#ffb224"),
            (live.GetProperty("supportUrl").GetString(), live.GetProperty("color").GetString()));
        Assert.Equal(("Moonlit Run", "Run under the moons.", "standard", true), (live.GetProperty("title").GetString(),
            live.GetProperty("description").GetString(), live.GetProperty("displayMode").GetString(),
            live.GetProperty("mobileFriendly").GetBoolean()));
        var maker = api.WorkspaceId.Replace('_', '-');
        Assert.Equal((maker, "Arrow keys move.\nSpace jumps."), (live.GetProperty("maker").GetProperty("handle").GetString(),
            live.GetProperty("controls").GetString()));
        Assert.Equal("""{"genre":"platformer"}""", live.GetProperty("labels").GetRawText());
        Assert.Equal(["Moonlit Run"], await CatalogTitlesAsync(api, "?q=Moonlit"));
        Assert.Equal(["Moonlit Run"], await CatalogTitlesAsync(api, "?label=genre:platformer"));
        Assert.Equal(2, (await api.GameAsync(gameId)).LiveMetadataRevision);

        var preview = await DetailsAsync(api, gameId, Owner, preview: true);
        Assert.Equal(("Moonlit Run", maker, "Arrow keys move.\nSpace jumps."),
            (preview.GetProperty("title").GetString(), preview.GetProperty("maker").GetProperty("handle").GetString(),
                preview.GetProperty("controls").GetString()));
        Assert.Equal(["keyboard", "touch"],
            preview.GetProperty("inputDevices").EnumerateArray().Select(d => d.GetString()));
    }

    [PostgresFact]
    public async Task A_game_leaving_and_rejoining_the_public_shows_its_details_to_whoever_may_play_it()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Public, published: true);
        var studio = $"/api/workspaces/{api.WorkspaceId}/games/{gameId}";
        async Task<HttpResponseMessage> Edit(string title, string audience) =>
            await api.SendAsync(HttpMethod.Put, studio, Owner, JsonContent.Create(new
                { title, description = "A test game", audience, stateToken = await VersionAsync(api, studio) }));

        // A team game shows its members every change at once, and stays published.
        using (var team = await Edit("Team title", "Team"))
            Assert.Equal(HttpStatusCode.OK, team.StatusCode);
        Assert.Equal("Team title", (await DetailsAsync(api, gameId, Viewer)).GetProperty("title").GetString());
        Assert.True((await api.GameAsync(gameId)).IsPublished);

        // Moving from a team to a public audience takes an explicit publish.
        using (var again = await Edit("Public title", "Public"))
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var game = await api.GameAsync(gameId);
        Assert.Equal((false, 3, 3), (game.IsPublished, game.MetadataRevision, game.LiveMetadataRevision));
        using (var hidden = await api.GetAsync($"/api/games/{gameId}", null))
            Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using (var stale = await api.SendAsync(HttpMethod.Put, $"{studio}/publication", Owner,
                   JsonContent.Create(new { published = true })))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var intended = game.ActiveReleaseId;
        game.ActiveReleaseId = Guid.NewGuid();
        using (var stale = await api.SendAsync(HttpMethod.Put, $"{studio}/publication", Owner,
                   JsonContent.Create(PublicationBody.For(game))))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        game.ActiveReleaseId = intended;
        Assert.False((await api.GameAsync(gameId)).IsPublished);
        using (var publish = await api.SendAsync(HttpMethod.Put, $"{studio}/publication", Owner,
                   JsonContent.Create(PublicationBody.For(game))))
            Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        Assert.Equal("Public title", (await DetailsAsync(api, gameId, null)).GetProperty("title").GetString());
        // First published when it was first listed publicly, which republishing doesn't move.
        var first = (await api.GameAsync(gameId)).FirstPublishedAt;
        Assert.NotNull(first);
        using (var unpublish = await api.SendAsync(HttpMethod.Put, $"{studio}/publication", Owner,
                   JsonContent.Create(new { published = false })))
            Assert.Equal(HttpStatusCode.OK, unpublish.StatusCode);
        using (var publish = await api.SendAsync(HttpMethod.Put, $"{studio}/publication", Owner,
                   JsonContent.Create(PublicationBody.For(game))))
            Assert.Equal(HttpStatusCode.OK, publish.StatusCode);
        Assert.Equal(first, (await api.GameAsync(gameId)).FirstPublishedAt);
    }

    [PostgresFact]
    public async Task A_public_games_achievement_edits_are_immediately_playable()
    {
        await using var api = await StartAsync();
        var gameId = await api.CreateGameAsync(GameAudience.Public, published: true);
        var studio = $"/api/workspaces/{api.WorkspaceId}/games/{gameId}";
        await api.DbAsync(db => db.Games.Where(g => g.Id == gameId).ExecuteUpdateAsync(set => set
            .SetProperty(g => g.AchievementsJson, """[{"id":"first_win","name":"First win","hidden":false}]""")
            .SetProperty(g => g.LiveAchievementsJson, """[{"id":"first_win","name":"First win","hidden":false}]""")));

        using (var edit = await api.SendAsync(HttpMethod.Put, $"{studio}/achievements", Owner, JsonContent.Create(new
               {
                   achievements = new object[]
                   {
                       new { id = "first_win", name = "First win" }, new { id = "cellar", name = "The cellar", hidden = true }
                   }
               })))
        {
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
            var view = await edit.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(2, view.GetProperty("achievements").GetArrayLength());
            Assert.False(view.TryGetProperty("pendingReview", out _));
        }
        var game = await api.GameAsync(gameId);
        Assert.Equal((true, 2, 2), (game.IsPublished, game.MetadataRevision, game.LiveMetadataRevision));
        Assert.Equal(2, (await ServiceAsync(api, gameId, Owner, "listAchievements", new { }, preview: true))
            .GetProperty("total").GetInt32());

        var page = await PageAsync(api, gameId);
        Assert.Equal((2, 1), (page.GetProperty("total").GetInt32(), page.GetProperty("hiddenLocked").GetInt32()));
        Assert.True((await ServiceAsync(api, gameId, Guest, "unlockAchievement", new { achievement = "cellar" }))
            .GetProperty("newlyUnlocked").GetBoolean());
        using var after = await api.GetAsync($"{studio}/achievements", Owner);
        var achievements = (await after.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("achievements");
        Assert.Equal(1, achievements[1].GetProperty("players").GetInt32());
    }

    private static async Task<JsonElement> PageAsync(GameMediaApi api, Guid gameId)
    {
        using var response = await api.GetAsync($"/api/games/{gameId}/achievements", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> ServiceAsync(GameMediaApi api, Guid gameId, string subject, string method,
        object payload, bool preview = false)
    {
        using var response = await api.SendAsync(HttpMethod.Post,
            $"/api/games/{gameId}/services{(preview ? "?preview=true" : "")}", subject,
            JsonContent.Create(new { method, payload }));
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> DetailsAsync(GameMediaApi api, Guid gameId, string? subject,
        bool preview = false)
    {
        using var response = await api.GetAsync($"/api/games/{gameId}" + (preview ? "?preview=true" : ""), subject);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<List<string?>> CatalogTitlesAsync(GameMediaApi api, string query)
    {
        using var response = await api.GetAsync("/api/games" + query, null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ListPage<JsonElement>>())!.Items
            .Select(card => card.GetProperty("title").GetString()).ToList();
    }
}
