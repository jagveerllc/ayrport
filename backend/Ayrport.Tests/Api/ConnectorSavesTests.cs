using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Domain.Access;
using Ayrport.Tests.Format;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>
/// Everything a chat can make, from the tool to a published page: with the real processor, and with the files coming from
/// the tool, the chat and the upload link.
/// </summary>
public sealed class ConnectorSavesTests : ConnectorWorkshop
{
    /// <summary>A version of one work, as its maker's own tools pack it.</summary>
    private static byte[] Tide(string version) => AyrBuilder.Work([], change: list => list["version"] = version).ToArray();

    [PostgresFact]
    public async Task A_file_of_a_work_comes_from_the_chat_or_over_the_link()
    {
        api.Chat = _ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Tide("1.0.0")) };
        var first = await Call("ayrport_save_artifact", new { title = "Tide", file = ChatFile("tide.ayr") });
        Assert.Equal("Pending", first.GetProperty("status").GetString());
        var titleId = (await ReadyAsync(first)).GetProperty("titleId").GetGuid();

        // The chat's file is gone, so the person adds it.
        api.Chat = _ => new(HttpStatusCode.Gone);
        var second = await Call("ayrport_save_artifact", new { titleId, file = ChatFile("tide.ayr") });
        Assert.Contains("couldn't be read from this chat", second.GetProperty("problem").GetString());
        Assert.Equal("Uploaded", (await SentAsync(Link(second), 0, Tide("1.1.0"))).GetProperty("state").GetString());
        var ready = await ReadyAsync(second);

        Assert.Equal(titleId, ready.GetProperty("titleId").GetGuid());
        await DbAsync(async db => Assert.Equal(["1.0.0", "1.1.0"],
            await db.WorkReleases.Where(r => r.IsValidated).Select(r => r.Version).Order().ToListAsync()));
        Assert.Equal(1, await CountAsync(db => db.Works));
    }

    [PostgresFact]
    public async Task A_work_from_a_chat_is_read_changed_and_published_when_it_says_who_it_is_for()
    {
        const string page = "<!doctype html><script type=\"module\">import { ayrport } from './ayrport.js';</script>";
        var pictures = 0;
        api.Chat = _ => { pictures++; return new(HttpStatusCode.OK) { Content = new ByteArrayContent(TestImages.Png(1600, 900)) }; };
        var first = await ReadyAsync(await Call("ayrport_save_artifact", new
        {
            title = "Tide", files = new[] { new { path = "index.html", content = page } }, cover = ChatFile("tide.png"),
            coverAltText = "A boat"
        }));
        var titleId = first.GetProperty("titleId").GetGuid();
        async Task<JsonElement> Read(params string[] paths) => await Call("ayrport_read_version", new { titleId, paths });
        async Task<JsonElement> Title() => (await Call("ayrport_title", new { titleId })).GetProperty("title");
        var version = await Read("ayrport.js", "index.html");
        var package = version.GetProperty("package");
        Assert.Equal(["ayrport.js", "cover.png", "index.html"], package.GetProperty("files").EnumerateArray()
            .Select(file => file.GetProperty("path").GetString()).Order(StringComparer.Ordinal));
        var texts = package.GetProperty("contents").EnumerateArray()
            .ToDictionary(file => file.GetProperty("path").GetString()!, file => file.GetProperty("text").GetString());
        Assert.Equal(page, texts["index.html"]);
        Assert.Contains("ayrport", texts["ayrport.js"]);
        Assert.Contains("cover.png isn't a text file", await ConnectorApi.RefusalAsync(mcp, "ayrport_read_version",
            new { titleId, paths = new[] { "cover.png" } }));

        // Nobody said who it is for, so it isn't for everyone, and asking changed nothing.
        var draft = await Title();
        Assert.Contains("who its content is for", await ConnectorApi.RefusalAsync(mcp, "ayrport_publish",
            new { titleId, stateToken = draft.GetProperty("stateToken").GetString(), audience = "Public" }));
        Assert.Equal(draft.GetRawText(), (await Title()).GetRawText());

        // The next version starts from this one's list. It keeps the id, and the cover that the chat doesn't have any more.
        var list = JsonNode.Parse(version.GetProperty("contentsList").GetRawText())!;
        list["version"] = "1.1.0";
        list["title"] = "Ebb";
        list["content"] = new JsonObject { ["audience"] = "everyone", ["notes"] = new JsonArray() };
        var second = await ReadyAsync(await Call("ayrport_save_artifact", new
        {
            titleId, files = new[] { new { path = "index.html", content = page }, new { path = "ayr.json", content = list.ToJsonString() } }
        }));
        var next = JsonNode.Parse((await Read()).GetProperty("contentsList").GetRawText())!;
        Assert.Equal(((string?)list["id"], "1.1.0", list["cover"]!.ToJsonString(), 1),
            ((string?)next["id"], (string?)next["version"], next["cover"]!.ToJsonString(), pictures));
        Assert.Equal(1, await CountAsync(db =>
            db.ReleaseFiles.Where(file => file.Path == "cover.png").Select(file => file.Sha256).Distinct()));
        var published = await PublishAsync(second);
        Assert.Equal((true, "Ebb", second.GetProperty("releaseId").GetGuid()), (published.GetProperty("isPublished").GetBoolean(),
            published.GetProperty("title").GetString(), published.GetProperty("activeReleaseId").GetGuid()));
    }

    [PostgresFact]
    public async Task A_link_ends_with_its_hour_with_a_newer_one_and_with_the_persons_rights()
    {
        foreach (var link in new[] { "", "ayrport_send_", "ayrport_send_" + new string('a', 43) })
        {
            using var unknown = await SendAsync(link, 0, [1]);
            await TeamPeople.AssertProblemAsync(unknown, HttpStatusCode.NotFound, "upload-link-ended");
        }

        var first = await Call("ayrport_save_artifact", new { title = "Song" });
        var titleId = first.GetProperty("titleId").GetGuid();
        var second = Link(await Call("ayrport_save_artifact", new { titleId }));
        using (var replaced = await SendAsync(Link(first), 0, Tide("1.0.0"))) Assert.Equal(HttpStatusCode.NotFound, replaced.StatusCode);
        using (var outside = await SendAsync(second, 1, [1])) Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);

        api.Memberships.With(ConnectorApi.Team, ConnectorApi.Subject, WorkspaceRole.Viewer);
        using (var refused = await SendAsync(second, 0, Tide("1.0.0"))) Assert.False(refused.IsSuccessStatusCode);
        Assert.Equal(0, await CountAsync(db => db.WorkUploads));
        api.Memberships.With(ConnectorApi.Team, ConnectorApi.Subject, WorkspaceRole.Member);

        await DbAsync(db => db.PendingVersions.ExecuteUpdateAsync(set => set.SetProperty(work => work.LinkEndsAt, DateTimeOffset.UtcNow)));
        using (var ended = await SendAsync(second, 0, Tide("1.0.0"))) Assert.Equal(HttpStatusCode.NotFound, ended.StatusCode);

        // The database keeps a hash of the link.
        await DbAsync(async db => Assert.DoesNotContain(second, await db.PendingVersions.Select(work => work.LinkHash).ToListAsync()));
    }

    [PostgresFact]
    public async Task A_browser_may_send_from_any_site_to_the_link_and_nowhere_else()
    {
        async Task<HttpResponseMessage> Preflight(string path, string method)
        {
            using var request = new HttpRequestMessage(HttpMethod.Options, path);
            request.Headers.Add("Origin", "https://box.chat.example");
            request.Headers.Add("Access-Control-Request-Method", method);
            request.Headers.Add("Access-Control-Request-Headers", "x-upload-link,content-type");
            return await visitor.SendAsync(request);
        }
        using var allowed = await Preflight("/api/upload-links/files/0", "POST");
        Assert.Equal("*", Assert.Single(allowed.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Contains("X-Upload-Link", Assert.Single(allowed.Headers.GetValues("Access-Control-Allow-Headers")));
        Assert.False(allowed.Headers.Contains("Access-Control-Allow-Credentials"));
        foreach (var path in new[] { $"/api/workspaces/{ConnectorApi.Team}/works", "/mcp", "/api/config" })
        {
            using var other = await Preflight(path, "POST");
            Assert.False(other.Headers.Contains("Access-Control-Allow-Origin"));
        }
        using var post = new HttpRequestMessage(HttpMethod.Post, $"/api/workspaces/{ConnectorApi.Team}/works");
        post.Headers.Add("Origin", "https://box.chat.example");
        post.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.SendAsync(post)).StatusCode);
    }
}
