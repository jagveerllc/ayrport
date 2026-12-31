using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ayrport.Api.Mcp;
using Ayrport.Application.Publishing;
using Ayrport.Format;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Format;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.Tools;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Http.Metadata;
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
    [InlineData("Pebble Path!", "pebble-path")]
    [InlineData("  Où est la mer ?", "ou-est-la-mer")]
    [InlineData("Maya's 2nd dream", "mayas-2nd-dream")]
    [InlineData("星の海", "title")]
    [InlineData("…", "title")]
    public void An_address_comes_from_the_title(string title, string slug) => Assert.Equal(slug, TitleSlug.Of(title));

    [Fact]
    public void An_address_stops_at_80_characters() =>
        Assert.Equal(string.Join('-', Enumerable.Repeat("long", 16)), TitleSlug.Of(string.Join(' ', Enumerable.Repeat("long", 40))));

    [Fact]
    public async Task An_assistant_reaches_its_tools_and_nothing_else_of_the_api()
    {
        using var app = api.Server();
        using var http = app.CreateClient();
        var metadata = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/mcp");
        Assert.Equal((ConnectorApi.Resource, "https://account.example.test"), (metadata.GetProperty("resource").GetString(),
            metadata.GetProperty("authorization_servers")[0].GetString()));
        Assert.Equal(["ayrport.read", "ayrport.write", "ayrport.project", "ayrport.publish"],
            metadata.GetProperty("scopes_supported").EnumerateArray().Select(scope => scope.GetString()!).ToArray());
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/mcp", null)).StatusCode);

        await using var client = await ConnectAsync(http);
        Assert.Equal(("ayrport", "Ayrport"), (client.ServerInfo?.Name, client.ServerInfo?.Title));
        // Claude shows only an icon that comes with the answer.
        Assert.StartsWith("data:image/jpeg;base64,", client.ServerInfo?.Icons?.First().Source);
        foreach (var path in new[] { "/api/workspaces", $"/api/workspaces/{Team}/works", $"/api/workspaces/{Team}/api-keys", "/api/me/data", "/api/collections" })
            await TeamPeople.AssertProblemAsync(await http.GetAsync(path), HttpStatusCode.Forbidden, "insufficient-scope");

        // Without connections, the address still takes API keys, and this token opens nothing.
        using var off = new AyrportApiFactory(new() { ["Features:connectors"] = "false" });
        using var closed = off.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await closed.GetAsync("/.well-known/oauth-protected-resource/mcp")).StatusCode);
        closed.DefaultRequestHeaders.Authorization = new("Bearer", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await closed.PostAsync("/mcp", null)).StatusCode);
    }

    [Fact]
    public async Task Every_tool_says_what_it_does_and_there_are_few()
    {
        var scratch = Directory.CreateTempSubdirectory("ayrport-connector-");
        try
        {
            // The tools of private projects are there too: with storage, and with the permission.
            api.Scopes = "ayrport.read ayrport.write ayrport.project ayrport.publish";
            using var app = api.Server(storage: scratch.FullName);
            using var http = app.CreateClient();
            await using var client = await ConnectAsync(http);
            var tools = await client.ListToolsAsync();
            Assert.Contains(tools, tool => tool.Name == "ayrport_save_project");
            // More of them, and assistants choose worse and some clients leave tools out.
            Assert.Equal(18, tools.Count);
            Assert.All(tools, tool =>
            {
                Assert.StartsWith("ayrport_", tool.Name);
                Assert.False(string.IsNullOrWhiteSpace(tool.ProtocolTool.Title));
                Assert.False(string.IsNullOrWhiteSpace(tool.ProtocolTool.Description));
                Assert.NotNull(tool.ProtocolTool.Meta?["securitySchemes"]);
                // The directories of ChatGPT and Claude refuse a tool that leaves out one of these.
                Assert.NotNull(tool.ProtocolTool.Annotations?.ReadOnlyHint);
                Assert.NotNull(tool.ProtocolTool.Annotations?.DestructiveHint);
                Assert.NotNull(tool.ProtocolTool.Annotations?.OpenWorldHint);
                Assert.Empty(ToolSchema.FindUnchecked(tool.JsonSchema));
            });
        }
        finally { scratch.Delete(recursive: true); }
    }

    [Fact]
    public async Task What_a_tool_does_not_take_is_named()
    {
        using var app = api.Server();
        using var http = app.CreateClient();
        await using var client = await ConnectAsync(http);
        Assert.Contains("titleId", await RefusalAsync(client, "ayrport_title", new { }));
        Assert.Contains("input.titleId", await RefusalAsync(client, "ayrport_title", new { titleId = "pebble-path" }));
        Assert.Contains("input.days", await RefusalAsync(client, "ayrport_stats", new { titleId = Guid.NewGuid(), days = "a week" }));
        Assert.Contains("altText", await RefusalAsync(client, "ayrport_save_artwork", new { titleId = Guid.NewGuid(), pictures = new[] { new { svg = "<svg/>" } } }));
    }

    [Fact]
    public async Task Permissions_are_live_on_list_call_and_upload()
    {
        using var app = api.Server();
        using var http = app.CreateClient();
        await using var client = await ConnectAsync(http);
        var tools = await client.ListToolsAsync();
        Assert.Equal(14, tools.Count);
        Assert.DoesNotContain(tools, tool => tool.Name == "ayrport_read_project");
        Assert.Contains("unavailable", await RefusalAsync(client, "ayrport_read_project", new { titleId = Guid.NewGuid() }));
        foreach (var name in new[] { "ayrport_publish", "ayrport_unpublish" })
        {
            var publish = tools.Single(t => t.Name == name).ProtocolTool;
            Assert.True(publish.Annotations!.DestructiveHint);
            Assert.True(publish.Annotations.OpenWorldHint);
        }
        var titleId = Guid.NewGuid();
        api.Paid = false;
        Assert.Equal(7, (await client.ListToolsAsync()).Count);
        await RefusalAsync(client, "ayrport_save_artifact",
            new { title = "Trial", files = new[] { new { path = "index.html", content = "Trial" } } });
        api.Paid = true;
        api.Role = "viewer";
        Assert.Equal(3, (await client.ListToolsAsync()).Count);
        await RefusalAsync(client, "ayrport_title", new { titleId });
        Assert.False((await CallAsync(client, "ayrport_context", new { })).GetProperty("studio").GetBoolean());
        api.Role = "owner";
        api.Scopes = "ayrport.read ayrport.write";
        Assert.Equal(12, (await client.ListToolsAsync()).Count);
        await RefusalAsync(client, "ayrport_publish", new { titleId, stateToken = "unused", audience = "Public" });
        await RefusalAsync(client, "ayrport_unpublish", new { titleId, stateToken = "unused" });
        api.Scopes = "ayrport.read";
        Assert.Equal(7, (await client.ListToolsAsync()).Count);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsync($"/mcp/uploads?work={titleId}", null)).StatusCode);
    }

    [Fact]
    public async Task The_box_in_the_chat_opens_only_this_site_and_writes_no_html()
    {
        using var app = api.Server();
        using var http = app.CreateClient();
        await using var client = await ConnectAsync(http);
        Assert.Equal("ui://ayrport/works.html", Assert.Single(await client.ListResourcesAsync()).Uri);
        var widget = Assert.IsType<TextResourceContents>(Assert.Single(
            (await client.ReadResourceAsync("ui://ayrport/works.html")).Contents));
        Assert.Equal("text/html;profile=mcp-app", widget.MimeType);
        Assert.Contains("ui/notifications/tool-result", widget.Text);
        Assert.Contains($"url.origin==='{Origin}'", widget.Text);
        Assert.DoesNotContain("__APP_ORIGIN__", widget.Text);
        Assert.DoesNotContain("innerHTML", widget.Text);
        // The rule for addresses lets through what the tools answer: a title, its page to open, a version's preview, Studio.
        var rule = new Regex(Regex.Match(widget.Text, @"/(\^.+?\$)/\.test\(url\.pathname\)").Groups[1].Value);
        foreach (var path in new[] { "/artifacts/{0}", "/artifacts/{0}/open", "/w/harbor-lab/works/{0}" })
            Assert.Matches(rule, string.Format(CultureInfo.InvariantCulture, path, Guid.NewGuid()));
        Assert.DoesNotMatch(rule, $"/works/{Guid.NewGuid()}");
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
        Assert.Equal(["file", "cover"], fields["ayrport_save_artifact"]);
        Assert.Equal(["logo", "files"], fields["ayrport_save_artwork"]);
        Assert.Equal(2, fields.Count);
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
        Task<string> Refused(object work) => RefusalAsync(client, "ayrport_save_artifact", work);
        var files = new[] { new { path = "index.html", content = "test" } };
        var chat = new { download_url = "https://files.oaiusercontent.com/a", file_id = "a" };
        Assert.Contains("../index.html", await Refused(new { title = "Tide",
            files = new[] { new { path = "../index.html", content = "test" } } }));
        Assert.Contains("1 MiB", await Refused(new { title = "Tide",
            files = new[] { new { path = "index.html", content = new string('a', 1024 * 1024 + 1) } } }));
        Assert.Contains("never both", await Refused(new { title = "Tide", files, file = chat }));
        Assert.Contains("has its cover in it", await Refused(new { title = "Tide", cover = chat }));
        Assert.Contains("couldn't be read", await Refused(new { title = "Tide", files, cover = chat }));
        Assert.Contains("a name", await Refused(new { files }));

        // What brings files counts with the uploads of the person: five a minute.
        for (var i = 0; i < 3; i++) Assert.Contains("a name", await Refused(new { files }));
        Assert.Contains("Upload limit reached", await Refused(new { files }));
        var tools = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(route => route.RoutePattern.RawText!.TrimEnd('/') == "/mcp");
        Assert.All(tools, route => Assert.Equal(4 * 1024 * 1024L,
            route.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize));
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
            var files = new[] { new { path = "index.html", content = "<!doctype html><title>Tide</title>" } };
            var saved = await CallAsync(mcp, "ayrport_save_artifact", new { title = "Tide", files });
            var titleId = saved.GetProperty("titleId").GetGuid();
            Assert.Equal(("artifact", "Pending", false), (saved.GetProperty("kind").GetString(), saved.GetProperty("status").GetString(),
                saved.GetProperty("isPublished").GetBoolean()));
            Assert.Contains("as many titles as its plan allows", await RefusalAsync(mcp, "ayrport_save_artifact", new { title = "Over limit", files }));
            var uploadId = saved.GetProperty("uploadId").GetGuid();

            async Task<JsonElement> Read() => (await CallAsync(mcp, "ayrport_title", new { titleId })).GetProperty("title");
            async Task<string> Token() => (await Read()).GetProperty("stateToken").GetString()!;
            Assert.Equal(("Private", "tide"), ((await Read()).GetProperty("audience").GetString(), await db.Works.Select(g => g.Slug).SingleAsync()));
            var labels = (await CallAsync(mcp, "ayrport_context", new { })).GetProperty("labelTypes").EnumerateArray().ToArray();
            Assert.Equal(["Genre", "Style", "Multiplayer"], labels.Select(type => type.GetProperty("name").GetString()));
            Assert.Equal(("genre", """{"key":"action","name":"Action"}""", true), (labels[0].GetProperty("key").GetString(),
                labels[0].GetProperty("values")[0].GetRawText(), labels[2].GetProperty("boolean").GetBoolean()));
            var stateToken = await Token();
            await RefusalAsync(mcp, "ayrport_edit_title", new { titleId, stateToken, labels = new { genre = "unheard-of" } });
            await RefusalAsync(mcp, "ayrport_edit_title", new { titleId, stateToken });
            await CallAsync(mcp, "ayrport_edit_title", new { titleId, stateToken, labels = new { genre = "arcade", multiplayer = false },
                download = true });
            Assert.Contains("changed meanwhile", await RefusalAsync(mcp, "ayrport_edit_title",
                new { titleId, stateToken, download = false }));
            Assert.Equal("Send the title's stateToken. ayrport_title gives it.",
                await RefusalAsync(mcp, "ayrport_edit_title", new { titleId, stateToken = "", download = false }));

            // What a program beside the assistant sent has a status here too.
            var link = $"/mcp/uploads?work={titleId}";
            ByteArrayContent Sent() => new(AyrBuilder.Work([]).ToArray()) { Headers = { ContentType = new(AyrFile.MediaType) } };
            var desktop = await http.PostAsync(link, Sent());
            Assert.Equal(HttpStatusCode.Accepted, desktop.StatusCode);
            var desktopId = (await desktop.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/mcp/uploads/{desktopId}")).StatusCode);
            Assert.Equal("Pending", (await CallAsync(mcp, "ayrport_upload_status", new { titleId, uploadId = desktopId })).GetProperty("status").GetString());

            // Only checked versions, as the isolated check leaves them.
            var quiet = TestVersions.Release(titleId, TestVersions.Says("Tide", "0.9.0") with { Content = ContentRating.Unknown });
            var first = TestVersions.Release(titleId, TestVersions.Says("Tide") with { Display = new(null, ["touch"], null) });
            var second = TestVersions.Release(titleId, TestVersions.Says("Ebb", "2.0.0"));
            db.WorkReleases.AddRange(quiet, first, second);
            await db.SaveChangesAsync();

            // A grant is for one workspace. The other one's titles, versions and uploads aren't there.
            api.Workspace = "ws_other";
            stateToken = StateTokens.Of(await db.Works.AsNoTracking().SingleAsync());
            foreach (var (tool, args) in new (string, object)[]
            {
                ("ayrport_title", new { titleId }), ("ayrport_stats", new { titleId }),
                ("ayrport_upload_status", new { titleId, uploadId }),
                ("ayrport_read_version", new { titleId, releaseId = first.Id }), ("ayrport_save_artifact", new { titleId, files }),
                ("ayrport_edit_title", new { titleId, stateToken, download = false }), ("ayrport_unpublish", new { titleId, stateToken }),
                ("ayrport_publish", new { titleId, stateToken, releaseId = first.Id, audience = "Public" })
            })
                Assert.DoesNotContain("changed meanwhile", await RefusalAsync(mcp, tool, args));
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/mcp/uploads/{desktopId}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync(link, Sent())).StatusCode);
            api.Workspace = Team;
            Assert.Equal(stateToken, await Token());

            Task<string> Refused(object asked) => RefusalAsync(mcp, "ayrport_publish", asked);
            Assert.Contains("The title is private", await Refused(new { titleId, stateToken, releaseId = first.Id }));
            Assert.Contains("no such version", await Refused(new { titleId, stateToken, releaseId = Guid.NewGuid(), audience = "Public" }));
            Assert.Contains("several versions", await Refused(new { titleId, stateToken, audience = "Public" }));
            Assert.Contains("who its content is for", await Refused(new { titleId, stateToken, releaseId = quiet.Id,
                audience = "Public" }));
            Assert.Contains("Choose Public", await Refused(new { titleId, stateToken, releaseId = first.Id, audience = "Everyone" }));
            // A refusal changes nothing, also not who the title is for.
            Assert.Equal(("Private", stateToken), ((await Read()).GetProperty("audience").GetString(), await Token()));
            var published = await CallAsync(mcp, "ayrport_publish", new { titleId, stateToken, releaseId = first.Id, audience = "Public" });
            Assert.Equal(("Public", $"{Origin}/artifacts/{titleId}", true), (published.GetProperty("audience").GetString(),
                published.GetProperty("publicUrl").GetString(), published.GetProperty("isPublished").GetBoolean()));
            // The answer to a request that was made before it is stale, whatever it asks for.
            Assert.Contains("changed meanwhile", await Refused(new { titleId, stateToken, releaseId = second.Id }));
            await RefusalAsync(mcp, "ayrport_unpublish", new { titleId, stateToken });
            Assert.Contains("who its content is for", await Refused(new { titleId, stateToken = await Token(), releaseId = quiet.Id }));
            Assert.Equal(first.Id, (await Read()).GetProperty("activeReleaseId").GetGuid());
            // Who can open a live title changes in place, for fewer people and for more.
            foreach (var audience in new[] { "Unlisted", "Public" })
            {
                var changed = await CallAsync(mcp, "ayrport_publish", new { titleId, stateToken = await Token(), audience });
                Assert.Equal((audience, true), (changed.GetProperty("audience").GetString(), changed.GetProperty("isPublished").GetBoolean()));
            }
            var play = await CallAsync(mcp, "ayrport_play", new { workId = titleId });
            Assert.Equal($"{Origin}/artifacts/{titleId}/open", play.GetProperty("items")[0].GetProperty("url").GetString());
            var found = await CallAsync(mcp, "ayrport_catalog", new { labels = new[] { "genre:arcade", "multiplayer:false" } });
            Assert.Equal("Arcade · touch", Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("subtitle").GetString());
            Assert.Empty((await CallAsync(mcp, "ayrport_catalog", new { labels = new[] { "genre:word" } })).GetProperty("items").EnumerateArray());
            await CallAsync(mcp, "ayrport_stats", new { titleId });

            api.Scopes = "ayrport.read ayrport.write";
            Assert.Contains("publishing permission",
                await RefusalAsync(mcp, "ayrport_edit_title", new { titleId, stateToken = await Token(), download = false }));
            api.Scopes = "ayrport.read ayrport.publish";
            var switched = await CallAsync(mcp, "ayrport_publish", new { titleId, stateToken = await Token(), releaseId = second.Id });
            Assert.Equal((second.Id, true, "Ebb"), (switched.GetProperty("activeReleaseId").GetGuid(),
                switched.GetProperty("isPublished").GetBoolean(), switched.GetProperty("title").GetString()));
            await CallAsync(mcp, "ayrport_unpublish", new { titleId, stateToken = await Token() });
            await RefusalAsync(mcp, "ayrport_play", new { workId = titleId });
        }
        finally { scratch.Delete(recursive: true); }
    }
}
