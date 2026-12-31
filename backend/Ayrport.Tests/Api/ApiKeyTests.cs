using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Publishing;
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
        var workspace = await PlayableWorks.PersonalAsync(owner);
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
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{root}/works")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/workspaces/{other}/works")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"{root}/works", new { })).StatusCode);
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
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"{root}/works")).StatusCode);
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
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"{root}/works", draft)).StatusCode);
        people.Accounts.Publishing(workspace, p => p with { Suspended = true });
        await TeamPeople.AssertProblemAsync(await client.PostAsJsonAsync($"{root}/works", draft),
            HttpStatusCode.PaymentRequired, "publishing-plan-required");
        people.Accounts.Leave(workspace, "member");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"{root}/works")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/api-keys/current")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{keys}/{key.Key.Id}")).StatusCode);
        Assert.Empty(await SeenBy(owner));
    }

    [PostgresFact]
    public async Task Project_keys_use_the_same_current_workspace_role_and_distinct_write_and_publish_permissions()
    {
        await using var people = await People();
        using var owner = people.As("creator");
        var workspace = people.Accounts.Team("project-keys", "creator");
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
            title = "Sunrise", description = "Fire over the station", slug = "sunrise"
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"{root}/works", draft)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await publisher.PostAsJsonAsync($"{root}/works", draft)).StatusCode);
        var created = await writer.PostAsJsonAsync($"{root}/works", draft);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var path = $"{root}/works/{id}";
        var details = await reader.GetFromJsonAsync<JsonElement>(path);
        var change = new
        {
            draft.title, draft.description, audience = "Public",
            stateToken = details.GetProperty("stateToken").GetString()
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await writer.PutAsJsonAsync(path, change)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await writer.PutAsJsonAsync(path + "/publication", new { published = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await publisher.PutAsJsonAsync(path + "/publication", new { published = true })).StatusCode);
        people.Accounts.Publishing(workspace, p => p with { Suspended = true });
        Assert.Equal(HttpStatusCode.PaymentRequired, (await writer.PostAsJsonAsync($"{root}/works",
            draft with { slug = "after-dark" })).StatusCode);
    }

    [PostgresFact]
    public async Task Writes_cannot_change_an_audience_or_live_work_and_publishing_needs_an_exact_target()
    {
        await using var people = await People();
        var owner = people.As("publisher");
        var workspace = await PlayableWorks.PersonalAsync(owner);
        var root = $"/api/workspaces/{workspace}";
        Guid workId;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            workId = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, published: false);
        }
        var path = $"{root}/works/{workId}";
        var write = await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write);
        var publish = await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Publish);
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        using var editor = host.ClientFor(write);
        using var publisher = host.ClientFor(publish);
        async Task<HttpStatusCode> Edit(string audience)
        {
            var work = await editor.GetFromJsonAsync<JsonElement>(path);
            var stateToken = work.GetProperty("stateToken").GetString();
            return (await editor.PutAsJsonAsync(path, new { title = "New game", description = "Draft", audience, stateToken })).StatusCode;
        }
        Assert.Equal(HttpStatusCode.Forbidden, await Edit("Private"));
        Assert.Equal(HttpStatusCode.OK, await Edit("Public"));
        var publication = $"{path}/publication";
        object target;
        await using (var db = people.Db()) target = PublicationBody.For(await db.Works.SingleAsync());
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
        var workspace = await PlayableWorks.PersonalAsync(owner);
        var team = people.Accounts.Team("studio-team", "publisher");
        Guid work;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            people.Accounts.Publish(team);
            work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
        }
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        async Task<HttpClient> Key(HttpClient person, string where, params string[] scopes) =>
            host.ClientFor(await TestKeys.MakeAsync(person, where, scopes));
        using var reader = await Key(owner, workspace, AgentScopes.Read);
        using var writer = await Key(owner, workspace, AgentScopes.Read, AgentScopes.Write);
        using var publisher = await Key(owner, workspace, AgentScopes.Read, AgentScopes.Publish);
        using var editor = await Key(owner, workspace, AgentScopes.All);
        var draft = new { title = "Shore", revision = 0, visibility = "private", items = new[] { new { id = work, note = "First" } } };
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
        var elsewhere = await PlayableWorks.PersonalAsync(other);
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
    public async Task Keys_read_the_boards_and_achievements_of_a_file_and_never_change_scores_or_an_active_version()
    {
        await using var people = await People();
        var owner = people.As("publisher");
        var workspace = await PlayableWorks.PersonalAsync(owner);
        var other = people.Accounts.Team("other-studio", "publisher", ("viewer", WorkspaceRole.Viewer));
        people.Accounts.Publish(workspace);
        people.Accounts.Publish(other);
        Guid work, otherWork, version;
        await using (var db = people.Db())
        {
            WorkContents Scored(WorkContents says) => says with
            {
                Boards = [new("lap", "Fastest lap", "lowest", "time")],
                Achievements = [new("first_lap", "First lap", "Finish a lap.", true)]
            };
            work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, change: Scored);
            otherWork = await PlayableWorks.SeedAsync(db, other, WorkAudience.Private, change: Scored);
            version = (await db.Works.SingleAsync(w => w.Id == work)).ActiveReleaseId!.Value;
        }
        await using var host = new AyrportApiFactory(Settings(people.ConnectionString)) { Accounts = people.Accounts };
        using var writer = host.ClientFor(await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write));
        using var editor = host.ClientFor(
            await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write, AgentScopes.Publish));
        using var viewer = host.ClientFor(await TestKeys.MakeAsync(people.As("viewer"), other));
        var path = $"/api/workspaces/{workspace}/works/{work}";

        var lap = Assert.Single((await writer.GetFromJsonAsync<JsonElement[]>($"{path}/boards"))!);
        Assert.Equal(("lap", "Fastest lap", "lowest"), (lap.GetProperty("board").GetString(), lap.GetProperty("title").GetString(),
            lap.GetProperty("order").GetString()));
        var first = Assert.Single((await writer.GetFromJsonAsync<JsonElement[]>($"{path}/achievements"))!);
        Assert.Equal(("first_lap", "First lap", true), (first.GetProperty("id").GetString(), first.GetProperty("title").GetString(),
            first.GetProperty("hidden").GetBoolean()));
        foreach (var list in new[] { "boards", "achievements" })
        {
            // Neither the other workspace nor its title under this one's address, although the key's person owns both.
            foreach (var home in new[] { workspace, other })
                Assert.Equal(HttpStatusCode.NotFound,
                    (await editor.GetAsync($"/api/workspaces/{home}/works/{otherWork}/{list}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await viewer.GetAsync($"/api/workspaces/{other}/works/{otherWork}/{list}")).StatusCode);
        }

        // Players' scores and progress are out of reach for every key.
        await TeamPeople.AssertProblemAsync(await editor.DeleteAsync($"{path}/boards/lap/scores"),
            HttpStatusCode.Forbidden, "insufficient-scope");
        await TeamPeople.AssertProblemAsync(await editor.PostAsJsonAsync($"/api/works/{work}/services",
            new { method = "unlockAchievement", payload = new { achievement = "first_lap" } }),
            HttpStatusCode.Forbidden, "insufficient-scope");

        // The version that players get changes only with Publish: the key is refused, not its person's role.
        var target = new
        {
            releaseId = version, stateToken = (await writer.GetFromJsonAsync<JsonElement>(path)).GetProperty("stateToken").GetString()
        };
        await TeamPeople.AssertProblemAsync(await writer.PutAsJsonAsync($"{path}/active-release", target),
            HttpStatusCode.Forbidden, "insufficient-scope");
        Assert.Equal(HttpStatusCode.OK, (await editor.PutAsJsonAsync($"{path}/active-release", target)).StatusCode);
    }
}
