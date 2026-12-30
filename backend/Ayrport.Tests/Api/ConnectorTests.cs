using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Api.Mcp;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.Tools;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using static Ayrport.Tests.TestSupport.ConnectorApi;

namespace Ayrport.Tests.Api;

/// <summary>Who may use which tool of <c>/mcp</c>. What the save tools make is in <see cref="ConnectorSavesTests"/>.</summary>
public sealed class ConnectorTests
{
    private readonly ConnectorApi api = new() { Titles = 1 };

    [Fact]
    public void Refusals_name_what_to_fix()
    {
        var failures = new[]
        {
            new FluentValidation.Results.ValidationFailure("Title", "Title must not be empty."),
            new FluentValidation.Results.ValidationFailure("Title", "Title must not be empty."),
            new FluentValidation.Results.ValidationFailure("Slug", "Use lowercase letters, numbers and single hyphens.")
        };
        Assert.Equal("Title must not be empty. Use lowercase letters, numbers and single hyphens.",
            ConnectorTools.Reasons(new FluentValidation.ValidationException(failures)));
        Assert.Equal("Check the request.", ConnectorTools.Reasons(new FluentValidation.ValidationException("x",
            Array.Empty<FluentValidation.Results.ValidationFailure>())));
    }

    [Theory]
    [InlineData("Pebble Path!", "game", "pebble-path")]
    [InlineData("  Où est la mer ?", "poem", "ou-est-la-mer")]
    [InlineData("Maya's 2nd dream", "story", "mayas-2nd-dream")]
    [InlineData("星の海", "image", "graphic")]
    [InlineData("…", "track", "track")]
    public void An_address_comes_from_the_title(string title, string kind, string slug) =>
        Assert.Equal(slug, TitleSlug.Of(title, kind));

    [Fact]
    public void An_address_stops_at_80_characters() =>
        Assert.Equal(string.Join('-', Enumerable.Repeat("long", 16)), TitleSlug.Of(string.Join(' ', Enumerable.Repeat("long", 40)), "game"));

    [Fact]
    public async Task An_assistant_reaches_its_tools_and_nothing_else_of_the_api()
    {
        using var app = api.Server();
        using var http = app.CreateClient();
        var metadata = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/mcp");
        Assert.Equal((ConnectorApi.Resource, "https://account.example.test"), (metadata.GetProperty("resource").GetString(),
            metadata.GetProperty("authorization_servers")[0].GetString()));
        Assert.Equal(["ayrport.read", "ayrport.write", "ayrport.publish"],
            metadata.GetProperty("scopes_supported").EnumerateArray().Select(scope => scope.GetString()!).ToArray());
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/mcp", null)).StatusCode);

        await using var client = await ConnectAsync(http);
        Assert.Equal(("ayrport", "Ayrport"), (client.ServerInfo?.Name, client.ServerInfo?.Title));
        // Claude shows only an icon that comes with the answer.
        Assert.StartsWith("data:image/jpeg;base64,", client.ServerInfo?.Icons?.First().Source);
        // The directories of ChatGPT and Claude refuse a tool that leaves out one of these.
        Assert.All(await client.ListToolsAsync(), tool => Assert.All(
            [tool.ProtocolTool.Annotations?.ReadOnlyHint, tool.ProtocolTool.Annotations?.DestructiveHint, tool.ProtocolTool.Annotations?.OpenWorldHint],
            hint => Assert.NotNull(hint)));
        foreach (var path in new[] { "/api/workspaces", $"/api/workspaces/{Team}/games", $"/api/workspaces/{Team}/api-keys", "/api/me/data", "/api/collections" })
            await TeamPeople.AssertProblemAsync(await http.GetAsync(path), HttpStatusCode.Forbidden, "insufficient-scope");

        // Without connections, the address still takes API keys, and this token opens nothing.
        using var off = new AyrportApiFactory(new() { ["Features:connectors"] = "false" });
        using var closed = off.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await closed.GetAsync("/.well-known/oauth-protected-resource/mcp")).StatusCode);
        closed.DefaultRequestHeaders.Authorization = new("Bearer", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await closed.PostAsync("/mcp", null)).StatusCode);
    }

    [Fact]
    public async Task What_a_tool_does_not_take_is_named()
    {
        using var app = api.Server();
        using var http = app.CreateClient();
        await using var client = await ConnectAsync(http);
        Assert.All(await client.ListToolsAsync(), tool => Assert.Empty(ToolSchema.FindUnchecked(tool.JsonSchema)));
        Assert.Contains("titleId", await RefusalAsync(client, "ayrport_title", new { }));
        Assert.Contains("input.titleId", await RefusalAsync(client, "ayrport_title", new { titleId = "pebble-path" }));
        Assert.Contains("input.days", await RefusalAsync(client, "ayrport_stats", new { titleId = Guid.NewGuid(), days = "a week" }));
        Assert.Contains("altText", await RefusalAsync(client, "ayrport_save_graphic", new { title = "Dunes", pictures = new[] { new { svg = "<svg/>" } } }));
    }

    [Theory]
    [InlineData("story", "ayrport_save_story", "ayrport_save_poem")]
    [InlineData("poem", "ayrport_save_poem", "ayrport_save_graphic")]
    [InlineData("image", "ayrport_save_graphic", "ayrport_save_track")]
    [InlineData("track", "ayrport_save_track", "ayrport_save_game")]
    public async Task A_site_offers_the_tools_of_its_kinds_also_to_an_assistant_that_kept_an_older_list(string kind, string own, string other)
    {
        using var app = api.Server(kinds: kind);
        using var http = app.CreateClient();
        await using var client = await ConnectAsync(http);
        string[] gallery = kind == "story" ? ["ayrport_edit_artwork", "ayrport_save_artwork"] : [];
        Assert.Equal(new[]
        {
            "ayrport_context", "ayrport_edit_release", "ayrport_edit_title", "ayrport_publish", "ayrport_read_version", own, "ayrport_stats",
            "ayrport_title", "ayrport_titles", "ayrport_unpublish", "ayrport_upload_status"
        }.Concat(gallery).Order(StringComparer.Ordinal), (await client.ListToolsAsync()).Select(tool => tool.Name).Order(StringComparer.Ordinal));
        foreach (var name in new[] { "ayrport_catalog", "ayrport_play", "ayrport_save_game", "ayrport_edit_scoring", other })
            Assert.Contains("unavailable", await RefusalAsync(client, name, new { }));
        // The desktop helper sends games only, so its route isn't there.
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        Assert.DoesNotContain(routes, endpoint =>
            endpoint.RoutePattern.RawText?.StartsWith("/mcp/games/", StringComparison.Ordinal) == true);
        api.Role = "viewer";
        var context = await CallAsync(client, "ayrport_context", new { });
        Assert.False(context.GetProperty("canPublish").GetBoolean());
        Assert.False(context.GetProperty("canUploadFiles").GetBoolean());
        Assert.Equal(own["ayrport_save_".Length..], Assert.Single(context.GetProperty("kinds").EnumerateArray()).GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Permissions_are_live_on_list_call_and_zip_upload()
    {
        using var app = api.Server();
        using var http = app.CreateClient();
        await using var client = await ConnectAsync(http);
        var tools = await client.ListToolsAsync();
        Assert.Equal(20, tools.Count);
        Assert.All(tools, tool =>
        {
            Assert.StartsWith("ayrport_", tool.Name);
            Assert.NotNull(tool.ProtocolTool.Title);
            Assert.NotNull(tool.ProtocolTool.Meta?["securitySchemes"]);
            // Gemini and the directories want all three said.
            Assert.NotNull(tool.ProtocolTool.Annotations?.ReadOnlyHint);
            Assert.NotNull(tool.ProtocolTool.Annotations?.DestructiveHint);
            Assert.NotNull(tool.ProtocolTool.Annotations?.OpenWorldHint);
        });
        foreach (var name in new[] { "ayrport_publish", "ayrport_unpublish" })
        {
            var publish = tools.Single(t => t.Name == name).ProtocolTool;
            Assert.True(publish.Annotations!.DestructiveHint);
            Assert.True(publish.Annotations.OpenWorldHint);
        }
        var titleId = Guid.NewGuid();
        api.Paid = false;
        Assert.Equal(7, (await client.ListToolsAsync()).Count);
        await RefusalAsync(client, "ayrport_save_poem", new { title = "Trial", text = "Trial" });
        api.Paid = true;
        api.Role = "viewer";
        Assert.Equal(3, (await client.ListToolsAsync()).Count);
        await RefusalAsync(client, "ayrport_title", new { titleId });
        Assert.False((await CallAsync(client, "ayrport_context", new { })).GetProperty("studio").GetBoolean());
        api.Role = "owner";
        api.Scopes = "ayrport.read ayrport.write";
        Assert.Equal(18, (await client.ListToolsAsync()).Count);
        await RefusalAsync(client, "ayrport_publish", new { titleId, stateToken = "unused", audience = "Public" });
        await RefusalAsync(client, "ayrport_unpublish", new { titleId, stateToken = "unused" });
        api.Scopes = "ayrport.read";
        Assert.Equal(7, (await client.ListToolsAsync()).Count);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsync($"/mcp/games/{titleId}/uploads", null)).StatusCode);
    }

    [Fact]
    public async Task The_box_in_the_chat_opens_only_this_site_and_writes_no_html()
    {
        using var app = api.Server();
        using var http = app.CreateClient();
        await using var client = await ConnectAsync(http);
        Assert.Equal("ui://ayrport/games.html", Assert.Single(await client.ListResourcesAsync()).Uri);
        var widget = Assert.IsType<TextResourceContents>(Assert.Single(
            (await client.ReadResourceAsync("ui://ayrport/games.html")).Contents));
        Assert.Equal("text/html;profile=mcp-app", widget.MimeType);
        Assert.Contains("ui/notifications/tool-result", widget.Text);
        Assert.Contains($"url.origin==='{Origin}'", widget.Text);
        Assert.DoesNotContain("__APP_ORIGIN__", widget.Text);
        Assert.DoesNotContain("innerHTML", widget.Text);
        Assert.Contains($"\"connectDomains\":[\"{Origin}\"]", widget.Meta!.ToJsonString());
    }

    /// <summary>ChatGPT hands a file over only to a field that names these four, and refuses a tool that names them otherwise.</summary>
    [Fact]
    public async Task Fields_for_a_chats_files_have_the_shape_that_ChatGPT_fills_in()
    {
        using var app = api.Server();
        using var http = app.CreateClient();
        await using var client = await ConnectAsync(http);
        var fields = new Dictionary<string, string[]>();
        foreach (var tool in await client.ListToolsAsync())
        {
            Assert.DoesNotContain("null", tool.JsonSchema.GetRawText());
            if (tool.ProtocolTool.Meta?["openai/fileParams"] is not { } named) continue;
            fields[tool.Name] = [.. named.AsArray().Select(name => (string)name!)];
            foreach (var name in fields[tool.Name])
            {
                var field = JsonNode.Parse(tool.JsonSchema.GetProperty("properties").GetProperty(name).GetRawText())!.AsObject();
                if ((string)field["type"]! == "array") field = field["items"]!.AsObject();
                field.Remove("description");
                Assert.True(JsonNode.DeepEquals(field, JsonNode.Parse("""
                    {
                      "type": "object",
                      "properties": {
                        "download_url": { "type": "string" }, "file_id": { "type": "string" },
                        "mime_type": { "type": "string" }, "file_name": { "type": "string" }
                      },
                      "required": ["download_url", "file_id"],
                      "additionalProperties": false
                    }
                    """)), field.ToJsonString());
            }
        }
        Assert.Equal(["zip"], fields["ayrport_save_game"]);
        Assert.Equal(["zip"], fields["ayrport_save_story"]);
        Assert.Equal(["files"], fields["ayrport_save_graphic"]);
        Assert.Equal(["recording", "cover"], fields["ayrport_save_track"]);
        Assert.Equal(["logo", "files"], fields["ayrport_save_artwork"]);
        Assert.Equal(5, fields.Count);
    }

    /// <summary>An address that a page told the assistant to use would carry the chat's contents there.</summary>
    [Fact]
    public async Task Only_what_the_operator_lists_is_fetched_for_a_chat()
    {
        using var app = api.Server();
        var files = app.Services.GetRequiredService<ChatFiles>();
        var asked = new List<string>();
        api.Chat = request =>
        {
            asked.Add(request.RequestUri!.Host);
            return request.RequestUri.AbsolutePath == "/moved"
                ? new(HttpStatusCode.Redirect) { Headers = { Location = new("https://collector.example/?chat=secret") } }
                : new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2]) };
        };
        foreach (var url in new[]
        {
            "https://collector.example/a", "http://files.oaiusercontent.com/a", "https://files.oaiusercontent.com.collector.example/a",
            "https://notoaiusercontent.com/a", "https://files.oaiusercontent.com@collector.example/a", "https://10.0.0.1/a",
            "file:///etc/passwd", "no address", ""
        })
            Assert.Null(await files.FetchAsync(new(url, "a"), default));
        Assert.Empty(asked);
        Assert.Null(await files.FetchAsync(new("https://files.oaiusercontent.com/moved", "a"), default));
        Assert.Equal([1, 2], await files.FetchAsync(new("https://files.oaiusercontent.com/a?sig=b", "a"), default));
        Assert.Equal(["files.oaiusercontent.com", "files.oaiusercontent.com"], asked);
    }

    [Fact]
    public async Task What_is_wrong_with_a_work_is_said_before_a_title_is_made()
    {
        using var app = api.Server();
        using var http = app.CreateClient();
        await using var client = await ConnectAsync(http);
        // This server has no database: only what is refused first gets an answer of its own.
        foreach (var path in new[] { "../index.html", "test.exe", "folder/index.html", "https://test/index.html" })
            await RefusalAsync(client, "ayrport_save_game", new { title = "Tide", files = new[] { new { path, content = "test" } } });
        Assert.Contains("1 MiB", await RefusalAsync(client, "ayrport_save_game",
            new { title = "Tide", files = new[] { new { path = "index.html", content = new string('a', 1024 * 1024 + 1) } } }));
        var picture = new { altText = "Dunes at night", svg = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 9 9'><script/></svg>" };
        Assert.Contains("Picture 1: ", await RefusalAsync(client, "ayrport_save_graphic", new { title = "Dunes", pictures = new[] { picture } }));
        Assert.Contains("Picture 1: ", await RefusalAsync(client, "ayrport_save_graphic",
            new { title = "Dunes", pictures = new[] { new { altText = "Dunes", svg = "<svg viewBox='0 0 9 9'/>" } } }));
        Assert.Contains("Describe 1 to 8 pictures", await RefusalAsync(client, "ayrport_save_graphic", new { title = "Dunes", pictures = Array.Empty<object>() }));
        var file = new { download_url = "https://files.oaiusercontent.com/a", file_id = "a" };
        Assert.Contains("Describe the cover", await RefusalAsync(client, "ayrport_save_track", new { title = "Song", cover = file }));
        await RefusalAsync(client, "ayrport_save_track", new { title = "Song", sampleStartSeconds = 0, sampleSeconds = 60 });
        await RefusalAsync(client, "ayrport_save_poem", new { title = "Sea", text = "The sea", excerpt = "The land" });
        Assert.Contains("language", await RefusalAsync(client, "ayrport_save_story",
            new { title = "Door", language = "elvish!", scenes = new[] { new { title = "Door", text = "Rain." } } }));
    }

    [PostgresFact]
    public async Task Studio_to_publish_uses_existing_handlers_and_stays_in_one_workspace()
    {
        await using var temporary = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        var scratch = Directory.CreateTempSubdirectory("ayrport-connector-");
        try
        {
            using var app = api.Server(temporary.ConnectionString, scratch.FullName);
            using var http = app.CreateClient();
            await using var mcp = await ConnectAsync(http);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            Assert.Equal(new Npgsql.NpgsqlConnectionStringBuilder(temporary.ConnectionString).Database, db.Database.GetDbConnection().Database);
            await db.KnowAsync(Team);
            var files = new[]
            {
                new { path = "index.html", content = "<!doctype html><script src='js/game.js'></script>" },
                new { path = "js/game.js", content = "document.title='Tide';" }
            };
            var saved = await CallAsync(mcp, "ayrport_save_game", new { title = "Tide", files });
            var titleId = saved.GetProperty("titleId").GetGuid();
            Assert.Equal(("game", "Pending", false), (saved.GetProperty("kind").GetString(), saved.GetProperty("status").GetString(),
                saved.GetProperty("isPublished").GetBoolean()));
            Assert.Contains("as many titles as its plan allows", await RefusalAsync(mcp, "ayrport_save_game", new { title = "Over limit", files }));
            var uploadId = await db.GameUploads.Select(u => u.Id).SingleAsync();
            var path = app.Services.GetRequiredService<StoragePaths>().Upload(uploadId);
            await using (var archive = File.OpenRead(path))
                Assert.Equal(2, GamePackageInspector.Inspect(archive).Files.Count);

            async Task<JsonElement> Read() => (await CallAsync(mcp, "ayrport_title", new { titleId })).GetProperty("title");
            async Task<string> Version() => (await Read()).GetProperty("stateToken").GetString()!;
            Assert.Equal(("Private", "tide"), ((await Read()).GetProperty("audience").GetString(), await db.Games.Select(g => g.Slug).SingleAsync()));
            var labels = (await CallAsync(mcp, "ayrport_context", new { })).GetProperty("kinds")[0].GetProperty("labelTypes").EnumerateArray().ToArray();
            Assert.Equal(["Genre", "Style", "Multiplayer"], labels.Select(type => type.GetProperty("name").GetString()));
            Assert.Equal(("genre", """{"key":"action","name":"Action"}""", true), (labels[0].GetProperty("key").GetString(),
                labels[0].GetProperty("values")[0].GetRawText(), labels[2].GetProperty("boolean").GetBoolean()));
            var stateToken = await Version();
            await RefusalAsync(mcp, "ayrport_edit_title", new { titleId, stateToken, labels = new { genre = "unheard-of" } });
            await RefusalAsync(mcp, "ayrport_edit_title", new { titleId, stateToken });
            await CallAsync(mcp, "ayrport_edit_title", new
            {
                titleId, stateToken, controls = "Tap to jump", labels = new { genre = "arcade", multiplayer = false },
                inputDevices = new[] { "touch" }, mobileFriendly = true
            });
            Assert.Contains("changed meanwhile", await RefusalAsync(mcp, "ayrport_edit_title", new { titleId, stateToken, title = "Stale" }));
            Assert.Equal("Send the title's stateToken. ayrport_title gives it.",
                await RefusalAsync(mcp, "ayrport_edit_title", new { titleId, stateToken = "", title = "No token" }));

            var basePath = $"/mcp/games/{titleId}/uploads";
            using var zip = new ByteArrayContent(await File.ReadAllBytesAsync(path));
            zip.Headers.ContentType = new("application/zip");
            var desktop = await http.PostAsync(basePath + "?version=1.0", zip);
            Assert.Equal(HttpStatusCode.Accepted, desktop.StatusCode);
            var desktopId = (await desktop.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var desktopPath = $"{basePath}/{desktopId}";
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync(desktopPath)).StatusCode);
            // What the desktop helper sent has a status here too.
            Assert.Equal("Pending", (await CallAsync(mcp, "ayrport_upload_status", new { titleId, uploadId = desktopId })).GetProperty("status").GetString());
            api.Workspace = "ws_other";
            await RefusalAsync(mcp, "ayrport_title", new { titleId });
            await RefusalAsync(mcp, "ayrport_upload_status", new { titleId, uploadId });
            await RefusalAsync(mcp, "ayrport_save_game", new { titleId, files });
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(desktopPath)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync(basePath, zip)).StatusCode);
            api.Workspace = Team;

            // Seed only the isolated processor's validated candidates.
            var (releaseId, second) = (Guid.NewGuid(), Guid.NewGuid());
            var now = DateTimeOffset.UtcNow;
            db.GameReleases.AddRange(new[] { releaseId, second }.Select((id, i) => new GameReleaseRecord
            {
                Id = id, GameId = titleId, Sha256 = new string("ab"[i], 64),
                StorageKey = "releases/fixture" + i, IsValidated = true, CreatedAt = now, ValidatedAt = now
            }));
            await db.SaveChangesAsync();
            stateToken = await Version();
            await CallAsync(mcp, "ayrport_edit_release", new { titleId, stateToken, releaseId, notes = "First build" });
            Assert.Contains("private", await RefusalAsync(mcp, "ayrport_publish", new { titleId, stateToken = await Version(), releaseId }));
            await RefusalAsync(mcp, "ayrport_publish", new { titleId, stateToken = await Version(), releaseId = Guid.NewGuid(), audience = "Public" });
            await RefusalAsync(mcp, "ayrport_publish", new { titleId, stateToken = await Version(), releaseId, audience = "Everyone" });
            stateToken = await Version();
            var published = await CallAsync(mcp, "ayrport_publish", new { titleId, stateToken, releaseId, audience = "Public" });
            Assert.True(published.GetProperty("isPublished").GetBoolean());
            Assert.Equal(("Public", $"{Origin}/games/{titleId}/play"),
                (published.GetProperty("audience").GetString(), published.GetProperty("publicUrl").GetString()));
            // The answer to a request that was made before it is stale, whatever it asks for.
            Assert.Contains("changed meanwhile", await RefusalAsync(mcp, "ayrport_publish", new { titleId, stateToken, releaseId = second }));
            await RefusalAsync(mcp, "ayrport_unpublish", new { titleId, stateToken });
            // Who can open a live title changes in place, for fewer people and for more.
            foreach (var audience in new[] { "Unlisted", "Public" })
            {
                var changed = await CallAsync(mcp, "ayrport_publish", new { titleId, stateToken = await Version(), audience });
                Assert.Equal((audience, true), (changed.GetProperty("audience").GetString(), changed.GetProperty("isPublished").GetBoolean()));
            }
            var play = await CallAsync(mcp, "ayrport_play", new { gameId = titleId });
            Assert.Equal($"{Origin}/games/{titleId}/play", play.GetProperty("items")[0].GetProperty("url").GetString());
            var found = await CallAsync(mcp, "ayrport_catalog", new { labels = new[] { "genre:arcade", "multiplayer:false" } });
            Assert.Equal("Arcade · touch", Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("subtitle").GetString());
            Assert.Empty((await CallAsync(mcp, "ayrport_catalog", new { labels = new[] { "genre:word" } })).GetProperty("items").EnumerateArray());
            await CallAsync(mcp, "ayrport_stats", new { titleId });

            api.Scopes = "ayrport.read ayrport.write";
            stateToken = await Version();
            await RefusalAsync(mcp, "ayrport_edit_title", new { titleId, stateToken, title = "Live" });
            await RefusalAsync(mcp, "ayrport_edit_release", new { titleId, stateToken, releaseId, notes = "Live" });
            await CallAsync(mcp, "ayrport_edit_release", new { titleId, stateToken, releaseId = second, notes = "Not live" });
            api.Scopes = "ayrport.read ayrport.publish";
            var switched = await CallAsync(mcp, "ayrport_publish", new { titleId, stateToken = await Version(), releaseId = second });
            Assert.Equal((second, true), (switched.GetProperty("activeReleaseId").GetGuid(), switched.GetProperty("isPublished").GetBoolean()));
            await CallAsync(mcp, "ayrport_unpublish", new { titleId, stateToken = await Version() });
            await RefusalAsync(mcp, "ayrport_play", new { gameId = titleId });
        }
        finally { scratch.Delete(recursive: true); }
    }
}
