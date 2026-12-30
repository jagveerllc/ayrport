using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime.Keys;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Client;

namespace Ayrport.Tests.Api;

public sealed class ApiKeyTests
{
    private static Dictionary<string, string?> Settings(string connection) => new()
    {
        ["ConnectionStrings:Database"] = connection, ["RateLimits:Sensitive"] = "100"
    };

    private static Task<TeamPeople> People() => TeamPeople.CreateAsync((connection, subject, claims) =>
        new AyrportApiFactory(Settings(connection), configure: builder => builder.UseTestSubject(subject, claims)));

    private static Task<McpClient> Connect(HttpClient client) => McpClient.CreateAsync(new HttpClientTransport(
        new HttpClientTransportOptions { Endpoint = new Uri(client.BaseAddress!, "/mcp") }, client),
        new McpClientOptions { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan });

    [PostgresFact]
    public async Task Existing_keys_cannot_bypass_catalog_narrowing_and_game_tools_skip_story_drafts()
    {
        await using var people = await People();
        using var owner = people.As("publisher");
        var workspace = await PlayableGames.PersonalAsync(owner);
        var root = $"/api/workspaces/{workspace}";
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var key = await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write);

        var storyOnly = Settings(people.ConnectionString);
        storyOnly["Catalog:EnabledKinds:0"] = "story";
        await using var host = new AyrportApiFactory(storyOnly) { Accounts = people.Accounts };
        using var client = host.ClientFor(key);
        var path = $"{root}/games";
        Assert.Empty((await client.GetFromJsonAsync<ListPage<JsonElement>>(path))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{path}/{game}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(path, new { slug = "no", title = "Game" })).StatusCode);
        var story = new { author = "Editor", language = "en", minutes = 3, suitability = "general" };
        var created = await client.PostAsJsonAsync(path, new { slug = "yes", title = "Story", kind = "story", work = story });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{path}/{id}")).StatusCode);
        await using var mcp = await Connect(client);
        var titles = (await mcp.CallToolAsync("ayrport_titles")).StructuredContent!.Value;
        Assert.Equal(id, Assert.Single(titles.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.True((await mcp.CallToolAsync("ayrport_title", new Dictionary<string, object?> { ["titleId"] = game })).IsError);

        // Simulate a rolling config change against the same temporary database.
        await using var mixed = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        using var mixedClient = mixed.ClientFor(key);
        Assert.Equal(2, (await mixedClient.GetFromJsonAsync<ListPage<JsonElement>>(path))!.Items.Count);
        await using var mixedMcp = await Connect(mixedClient);
        var list = (await mixedMcp.CallToolAsync("ayrport_titles")).StructuredContent!.Value;
        Assert.Equal(new[] { game, id }.Order(), list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Order());
    }

    [PostgresFact]
    public async Task Only_a_valid_personal_key_can_discover_its_workspace_id()
    {
        const string current = "/api/api-keys/current";
        await using var people = await People();
        var owner = people.As("publisher");
        var workspace = people.Accounts.Team("studio-team", "publisher");
        var keys = await TestKeys.PathAsync(owner, workspace);
        var key = await TestKeys.MakeAsync(owner, workspace);
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        using var client = host.ClientFor(key);

        using var response = await client.GetAsync(current);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl is { NoStore: true, Private: true });
        var field = Assert.Single((await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateObject());
        Assert.Equal("workspaceId", field.Name);
        Assert.Equal(workspace, field.Value.GetString());

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync(current)).StatusCode);
        using var oauth = host.ClientFor("jgmcp_missing");
        Assert.Equal(HttpStatusCode.Unauthorized, (await oauth.GetAsync(current)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{keys}/{key.Key.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(current)).StatusCode);
    }

    [PostgresFact]
    public async Task Key_is_shown_once_in_one_workspace_and_never_manages_credentials()
    {
        await using var people = await People();
        var owner = people.As("publisher");
        var workspace = await PlayableGames.PersonalAsync(owner);
        var other = people.Accounts.Team("other-team", "publisher");
        var root = $"/api/workspaces/{workspace}";
        var keys = await TestKeys.PathAsync(owner, workspace);
        var key = await TestKeys.MakeAsync(owner, workspace);
        Assert.StartsWith("ayrport_pat_", key.Secret);
        Assert.Equal([AgentScopes.Read], key.Key.Scopes);
        using var list = await owner.GetAsync(keys);
        Assert.Equal("no-store", list.Headers.CacheControl?.ToString());
        Assert.DoesNotContain(key.Secret, await list.Content.ReadAsStringAsync());
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        using var client = host.ClientFor(key);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{root}/games")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/workspaces/{other}/games")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{root}/games", new { })).StatusCode);
        foreach (var path in new[] { keys, "/api/workspaces", "/api/me/data" })
            await TeamPeople.AssertProblemAsync(await client.GetAsync(path), HttpStatusCode.Forbidden, "insufficient-scope");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(keys, new { name = "child" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"{keys}/{key.Key.Id}")).StatusCode);
        await using var mcp = await Connect(client);
        var tools = await mcp.ListToolsAsync();
        Assert.Contains(tools, tool => tool.Name == "ayrport_titles");
        Assert.All(tools, tool => Assert.Null(tool.ProtocolTool.Meta?["securitySchemes"]));
        Assert.DoesNotContain(tools, tool => tool.Name is "ayrport_publish" or "ayrport_save_artifact");
        Assert.False((await mcp.CallToolAsync("ayrport_titles")).IsError == true);
        Assert.True((await mcp.CallToolAsync("ayrport_save_artifact")).IsError);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{keys}/{key.Key.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"{root}/games")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/mcp", null)).StatusCode);
    }

    [PostgresFact]
    public async Task A_key_does_what_its_person_may_now_and_Owners_and_Admins_see_and_revoke_it()
    {
        await using var people = await People();
        var owner = people.As("owner");
        var member = people.As("member");
        var workspace = people.Accounts.Team("studio-team", "owner");
        people.Accounts.Join(workspace, "member", WorkspaceRole.Member);
        people.Accounts.Join(workspace, "other", WorkspaceRole.Member);
        var root = $"/api/workspaces/{workspace}";
        var keys = await TestKeys.PathAsync(owner, workspace);
        // Without the right to publish, a key may only read.
        await TeamPeople.AssertProblemAsync(await member.PostAsJsonAsync(keys, new NewApiKey("CI", AgentScopes.All, null)),
            HttpStatusCode.UnprocessableEntity, "scope-not-allowed");
        people.Accounts.Publish(workspace);
        var key = await TestKeys.MakeAsync(member, workspace, AgentScopes.All);
        async Task<IEnumerable<(Guid Id, bool Mine)>> SeenBy(HttpClient person) =>
            (await person.GetFromJsonAsync<JsonElement>(keys)).GetProperty("items").Deserialize<ApiKeyView[]>(JsonSerializerOptions.Web)!
            .Select(k => (k.Id, k.Mine));
        Assert.Equal([(key.Key.Id, true)], await SeenBy(member));
        Assert.Equal([(key.Key.Id, false)], await SeenBy(owner));
        Assert.Empty(await SeenBy(people.As("other")));
        Assert.Equal(HttpStatusCode.NotFound, (await people.As("other").DeleteAsync($"{keys}/{key.Key.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await people.As("stranger").GetAsync(keys)).StatusCode);
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        using var client = host.ClientFor(key);
        var draft = new { title = "Test game", slug = "test-game", description = "Test the build." };
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"{root}/games", draft)).StatusCode);
        people.Accounts.Publishing(workspace, p => p with { Suspended = true });
        await TeamPeople.AssertProblemAsync(await client.PostAsJsonAsync($"{root}/games", draft),
            HttpStatusCode.PaymentRequired, "publishing-plan-required");
        people.Accounts.Leave(workspace, "member");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"{root}/games")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/api-keys/current")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{keys}/{key.Key.Id}")).StatusCode);
        Assert.Empty(await SeenBy(owner));
    }

    [PostgresFact]
    public async Task Story_keys_use_the_same_current_workspace_role_and_distinct_write_and_publish_permissions()
    {
        await using var people = await People();
        using var owner = people.As("creator");
        var workspace = people.Accounts.Team("story-keys", "creator");
        var root = $"/api/workspaces/{workspace}";
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var read = await TestKeys.MakeAsync(owner, workspace);
        var write = await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write);
        var publish = await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Publish);
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        using var reader = host.ClientFor(read);
        using var writer = host.ClientFor(write);
        using var publisher = host.ClientFor(publish);
        var draft = new
        {
            title = "Sunrise", description = "Fire over the station", slug = "sunrise", kind = "story",
            work = new { author = "S. Lee", language = "en", minutes = 4, suitability = "general" }
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"{root}/games", draft)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await publisher.PostAsJsonAsync($"{root}/games", draft)).StatusCode);
        var created = await writer.PostAsJsonAsync($"{root}/games", draft);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var path = $"{root}/games/{id}";
        var details = await reader.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal("story", details.GetProperty("kind").GetString());
        var change = new
        {
            draft.title, draft.description, draft.work, audience = "Public",
            stateToken = details.GetProperty("stateToken").GetString()
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await writer.PutAsJsonAsync(path, change)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await writer.PutAsJsonAsync(path + "/publication", new { published = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await publisher.PutAsJsonAsync(path + "/publication", new { published = true })).StatusCode);
        people.Accounts.Publishing(workspace, p => p with { Suspended = true });
        Assert.Equal(HttpStatusCode.PaymentRequired, (await writer.PostAsJsonAsync($"{root}/games",
            draft with { slug = "after-dark" })).StatusCode);
    }

    [PostgresFact]
    public async Task Writes_cannot_change_an_audience_or_live_game_and_publishing_needs_an_exact_target()
    {
        await using var people = await People();
        var owner = people.As("publisher");
        var workspace = await PlayableGames.PersonalAsync(owner);
        var root = $"/api/workspaces/{workspace}";
        Guid gameId;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            gameId = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, published: false);
        }
        var path = $"{root}/games/{gameId}";
        var write = await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write);
        var publish = await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Publish);
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        using var editor = host.ClientFor(write);
        using var publisher = host.ClientFor(publish);
        async Task<HttpStatusCode> Edit(string audience)
        {
            var game = await editor.GetFromJsonAsync<JsonElement>(path);
            var stateToken = game.GetProperty("stateToken").GetString();
            return (await editor.PutAsJsonAsync(path, new { title = "New game", description = "Draft", audience, stateToken })).StatusCode;
        }
        Assert.Equal(HttpStatusCode.Forbidden, await Edit("Private"));
        Assert.Equal(HttpStatusCode.OK, await Edit("Public"));
        var publication = $"{path}/publication";
        object target;
        await using (var db = people.Db()) target = PublicationBody.For(await db.Games.SingleAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PutAsJsonAsync(publication, target)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await publisher.PutAsJsonAsync(publication, new { published = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await publisher.PutAsJsonAsync(publication, target)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await Edit("Public"));
        Assert.Equal(HttpStatusCode.Forbidden, (await publisher.PostAsJsonAsync($"{path}/delete", new { })).StatusCode);
    }

    [PostgresFact]
    public async Task Keys_of_a_Personal_workspace_read_and_save_their_owners_collections_and_share_them_only_with_Publish()
    {
        await using var people = await People();
        var owner = people.As("publisher");
        var workspace = await PlayableGames.PersonalAsync(owner);
        var team = people.Accounts.Team("studio-team", "publisher");
        Guid game;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            people.Accounts.Publish(team);
            game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        }
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        async Task<HttpClient> Key(HttpClient person, string where, params string[] scopes) =>
            host.ClientFor(await TestKeys.MakeAsync(person, where, scopes));
        using var reader = await Key(owner, workspace, AgentScopes.Read);
        using var writer = await Key(owner, workspace, AgentScopes.Read, AgentScopes.Write);
        using var publisher = await Key(owner, workspace, AgentScopes.Read, AgentScopes.Publish);
        using var editor = await Key(owner, workspace, AgentScopes.All);
        var draft = new { title = "Shore", revision = 0, visibility = "private", items = new[] { new { id = game, note = "First" } } };
        static Task Refused(HttpResponseMessage response) =>
            TeamPeople.AssertProblemAsync(response, HttpStatusCode.Forbidden, "insufficient-scope");
        async Task<JsonElement> Read(HttpClient client, string address) => await client.GetFromJsonAsync<JsonElement>(address);

        // Saving needs Write, and sharing Publish as well.
        var path = $"/api/collections/{Guid.NewGuid()}";
        await Refused(await reader.PutAsJsonAsync(path, draft));
        await Refused(await publisher.PutAsJsonAsync(path, draft));
        await Refused(await writer.PutAsJsonAsync(path, draft with { visibility = "public" }));
        await Refused(await writer.PutAsJsonAsync(path, draft with { visibility = "unlisted" }));
        Assert.Empty((await Read(owner, "/api/collections?mine=true")).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await writer.PutAsJsonAsync(path, draft)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await writer.PutAsJsonAsync(path, draft with { title = "Coast", revision = 1 })).StatusCode);
        Assert.Equal("Coast", Assert.Single((await Read(reader, "/api/collections?mine=true")).GetProperty("items").EnumerateArray())
            .GetProperty("title").GetString());
        // It isn't public, so it isn't among everybody's.
        Assert.Empty((await Read(reader, "/api/collections")).GetProperty("items").EnumerateArray());
        Assert.True((await Read(reader, path)).GetProperty("mine").GetBoolean());
        await Refused(await reader.DeleteAsync(path + "/cover"));
        Assert.Equal(HttpStatusCode.NoContent, (await writer.DeleteAsync(path + "/cover")).StatusCode);
        await Refused(await writer.PutAsJsonAsync(path, draft with { revision = 2, visibility = "public" }));
        Assert.Equal(HttpStatusCode.OK, (await editor.PutAsJsonAsync(path, draft with { revision = 2, visibility = "public" })).StatusCode);

        // A shared one is not for a key without Publish any more, not even to take it back.
        await Refused(await writer.PutAsJsonAsync(path, draft with { title = "Changed", revision = 3, visibility = "public" }));
        await Refused(await writer.PutAsJsonAsync(path, draft with { revision = 3 }));
        await Refused(await writer.DeleteAsync(path + "/cover"));
        await TeamPeople.AssertProblemAsync(await writer.PutAsJsonAsync(path, draft with { revision = 2 }),
            HttpStatusCode.Conflict, "collection-conflict");
        var shared = await Read(people.As("stranger"), path);
        Assert.Equal(("Shore", 3L, false), (shared.GetProperty("title").GetString(), shared.GetProperty("revision").GetInt64(),
            shared.GetProperty("mine").GetBoolean()));
        await Refused(await editor.DeleteAsync(path));

        // A Team's key reaches none of them, whatever it may do in the Team.
        using var teamKey = await Key(owner, team, AgentScopes.All);
        await Refused(await teamKey.GetAsync("/api/collections"));
        await Refused(await teamKey.GetAsync(path));
        await Refused(await teamKey.DeleteAsync(path + "/cover"));
        await Refused(await teamKey.PutAsJsonAsync($"/api/collections/{Guid.NewGuid()}", draft));
        await Refused(await teamKey.PutAsJsonAsync(path, draft with { revision = 3 }));

        // Somebody else's key sees what everybody sees, and changes nothing.
        var other = people.As("other");
        var elsewhere = await PlayableGames.PersonalAsync(other);
        people.Accounts.Publish(elsewhere);
        using var stranger = await Key(other, elsewhere, AgentScopes.All);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PutAsJsonAsync(path, draft with { title = "Mine", revision = 3 })).StatusCode);
        await TeamPeople.AssertProblemAsync(await stranger.PutAsJsonAsync(path, draft with { title = "Mine" }),
            HttpStatusCode.Conflict, "collection-conflict");
        Assert.Equal(HttpStatusCode.OK, (await editor.PutAsJsonAsync(path, draft with { revision = 3 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(path)).StatusCode);
        Assert.Empty((await Read(stranger, "/api/collections")).GetProperty("items").EnumerateArray());
        Assert.Equal("Shore", (await Read(owner, path)).GetProperty("title").GetString());

        // A key does no more than its person may do now: without the right to publish it only reads.
        people.Accounts.Publishing(workspace, right => right with { CanPublish = false });
        await Refused(await editor.PutAsJsonAsync(path, draft with { revision = 4 }));
        Assert.Equal(4, (await Read(editor, path)).GetProperty("revision").GetInt64());
    }

    [PostgresFact]
    public async Task Keys_manage_board_and_achievement_definitions_within_their_workspace_and_scope()
    {
        await using var people = await People();
        var owner = people.As("publisher");
        var workspace = await PlayableGames.PersonalAsync(owner);
        var other = people.Accounts.Team("other-studio", "publisher");
        Guid game, otherGame;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            people.Accounts.Publish(other);
            game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, published: false);
            otherGame = await PlayableGames.SeedAsync(db, other, GameAudience.Private, published: false);
        }
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        async Task<HttpClient> Key(params string[] scopes) => host.ClientFor(await TestKeys.MakeAsync(owner, workspace, scopes));
        using var reader = await Key(AgentScopes.Read);
        using var writer = await Key(AgentScopes.Read, AgentScopes.Write);
        using var publisher = await Key(AgentScopes.Read, AgentScopes.Publish);
        using var editor = await Key(AgentScopes.Read, AgentScopes.Write, AgentScopes.Publish);
        var viewer = people.As("viewer");
        people.Accounts.Join(other, "viewer", WorkspaceRole.Viewer);
        using var viewerClient = host.ClientFor(await TestKeys.MakeAsync(viewer, other));
        foreach (var resource in new[] { "boards", "achievements" })
        {
            var otherPath = $"/api/workspaces/{other}/games/{otherGame}/{resource}";
            Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(otherPath)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await viewerClient.GetAsync(otherPath)).StatusCode);
        }
        var path = $"/api/workspaces/{workspace}/games/{game}";
        var board = new { title = "Fastest lap", order = "ascending", format = "time", decimals = 0 };
        var achievement = new { id = "first_lap", name = "First lap", description = "Finish a lap.", hidden = true };
        var list = new { achievements = new[] { achievement } };
        foreach (var (suffix, body) in new (string, object)[] { ("boards/lap", board), ("achievements", list) })
        {
            foreach (var denied in new[] { reader, publisher })
                await TeamPeople.AssertProblemAsync(await denied.PutAsJsonAsync($"{path}/{suffix}", body),
                    HttpStatusCode.Forbidden, "insufficient-scope");
            foreach (var target in new[] { workspace, other })
                Assert.Equal(HttpStatusCode.NotFound, (await editor.PutAsJsonAsync(
                    $"/api/workspaces/{target}/games/{otherGame}/{suffix}", body)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await writer.PutAsJsonAsync($"{path}/{suffix}", body)).StatusCode);
        }

        async Task VerifyDefinitions(string title, string name)
        {
            var lap = Assert.Single((await reader.GetFromJsonAsync<JsonElement>($"{path}/boards")).EnumerateArray());
            Assert.Equal(("lap", title, "ascending", "time", 0), (lap.GetProperty("board").GetString(),
                lap.GetProperty("title").GetString(), lap.GetProperty("order").GetString(),
                lap.GetProperty("format").GetString(), lap.GetProperty("decimals").GetInt32()));
            Assert.False(lap.TryGetProperty("top", out _));
            var definitions = await reader.GetFromJsonAsync<JsonElement>($"{path}/achievements");
            var first = Assert.Single(definitions.GetProperty("achievements").EnumerateArray());
            Assert.Equal(("first_lap", name, "Finish a lap.", true), (first.GetProperty("id").GetString(),
                first.GetProperty("name").GetString(), first.GetProperty("description").GetString(),
                first.GetProperty("hidden").GetBoolean()));
            Assert.False(first.TryGetProperty("unlockedAt", out _));
        }
        await VerifyDefinitions(board.title, achievement.name);
        object publication;
        await using (var db = people.Db())
            publication = PublicationBody.For(await db.Games.SingleAsync(g => g.Id == game));
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"{path}/publication", publication)).StatusCode);

        var renamed = board with { title = "Best lap" };
        var updated = new { achievements = new[] { achievement with { name = "One down" } } };
        await TeamPeople.AssertProblemAsync(await writer.PutAsJsonAsync($"{path}/boards/lap", renamed),
            HttpStatusCode.Forbidden, "insufficient-scope");
        await TeamPeople.AssertProblemAsync(await writer.PutAsJsonAsync($"{path}/achievements", updated),
            HttpStatusCode.Forbidden, "insufficient-scope");
        await VerifyDefinitions(board.title, achievement.name);
        // So do the live details and the active release: the key is refused, not the person's role.
        var live = await writer.GetFromJsonAsync<JsonElement>(path);
        var details = new
        {
            title = "Renamed live", description = "", audience = "public",
            stateToken = live.GetProperty("stateToken").GetString()
        };
        var release = Assert.Single((await writer.GetFromJsonAsync<JsonElement[]>($"{path}/releases"))!)
            .GetProperty("id").GetGuid();
        await TeamPeople.AssertProblemAsync(await writer.PutAsJsonAsync(path, details),
            HttpStatusCode.Forbidden, "insufficient-scope");
        await TeamPeople.AssertProblemAsync(await writer.PatchAsJsonAsync($"{path}/releases/{release}",
            new { version = "2.0", details.stateToken }), HttpStatusCode.Forbidden, "insufficient-scope");
        Assert.Equal(HttpStatusCode.OK, (await editor.PutAsJsonAsync($"{path}/boards/lap", renamed)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await editor.PutAsJsonAsync($"{path}/achievements", updated)).StatusCode);
        await VerifyDefinitions(renamed.title, updated.achievements[0].name);
        await TeamPeople.AssertProblemAsync(await editor.DeleteAsync($"{path}/boards/lap"),
            HttpStatusCode.Forbidden, "insufficient-scope");
        await TeamPeople.AssertProblemAsync(await editor.PostAsJsonAsync($"/api/games/{game}/services",
            new { method = "unlockAchievement", payload = new { achievement = "first_lap" } }),
            HttpStatusCode.Forbidden, "insufficient-scope");
    }
}
