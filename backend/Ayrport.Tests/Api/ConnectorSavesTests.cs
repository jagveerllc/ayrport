using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModelContextProtocol.Client;

namespace Ayrport.Tests.Api;

/// <summary>
/// Everything a chat can make, from the tool to a published page: with the real processor, and with the files coming from
/// the tool, the chat and the upload link.
/// </summary>
public sealed class ConnectorSavesTests : ConnectorWorkshop
{
    private static byte[] Zip()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("index.html").Open()))
                writer.Write("<!doctype html><title>Tide</title>");
            using (var manifest = new StreamWriter(zip.CreateEntry("ayrport-game.json").Open()))
                manifest.Write(ArtifactOutput.DefaultManifest);
        }
        return stream.ToArray();
    }

    [PostgresFact]
    public async Task A_build_of_a_work_comes_from_the_chat_or_over_the_link()
    {
        api.Chat = _ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Zip()) };
        var first = await Call("ayrport_save_artifact", new { title = "Tide", zip = ChatFile("tide.zip"), version = "1.0" });
        Assert.Equal("Pending", first.GetProperty("status").GetString());
        var titleId = (await ReadyAsync(first)).GetProperty("titleId").GetGuid();

        // The chat's file is gone, so the person adds it.
        api.Chat = _ => new(HttpStatusCode.Gone);
        var second = await Call("ayrport_save_artifact", new { titleId, zip = ChatFile("tide.zip"), version = "1.1" });
        Assert.Contains("couldn't be read from this chat", second.GetProperty("problem").GetString());
        Assert.Equal("Uploaded", (await SentAsync(Link(second), 0, Zip())).GetProperty("state").GetString());
        var ready = await ReadyAsync(second);

        Assert.Equal(titleId, ready.GetProperty("titleId").GetGuid());
        await DbAsync(async db => Assert.Equal(["1.0", "1.1"], await db.WorkReleases.Where(r => r.IsValidated).Select(r => r.Version).Order().ToListAsync()));
        Assert.Equal(1, await CountAsync(db => db.Works));
    }

    [PostgresFact]
    public async Task A_first_version_from_a_chat_has_the_sdk_that_its_pages_load_and_is_published_without_its_id()
    {
        var ready = await ReadyAsync(await Call("ayrport_save_artifact", new
        {
            title = "Tide",
            files = new[]
            {
                new { path = "index.html", content = "<!doctype html><script src=\"ayrport.v2.js\"></script>" },
                new { path = "levels/two.html", content = "<!doctype html><script defer src='../ayrport.v2.js?v=2'></script><script src=https://example.org/ayrport.v2.js></script>" },
                new { path = "levels/three.html", content = "<!doctype html><script src=\"lib/ayrport.v2.js\"></script>" },
                new { path = "levels/lib/ayrport.v2.js", content = "'my own copy'" }
            }
        }));
        var titleId = ready.GetProperty("titleId").GetGuid();
        async Task<JsonElement> Read(params string[] paths) =>
            (await Call("ayrport_read_version", new { titleId, paths })).GetProperty("package");
        Assert.Equal(["ayrport-game.json", "ayrport.v2.js", "index.html", "levels/lib/ayrport.v2.js", "levels/three.html", "levels/two.html"],
            (await Read()).GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString()).Order(StringComparer.Ordinal));
        var scripts = (await Read("ayrport.v2.js", "levels/lib/ayrport.v2.js")).GetProperty("contents");
        Assert.Contains("window.Ayrport", scripts[0].GetProperty("text").GetString());
        Assert.Equal("'my own copy'", scripts[1].GetProperty("text").GetString());

        var stateToken = (await Call("ayrport_title", new { titleId })).GetProperty("title").GetProperty("stateToken").GetString();
        var published = await Call("ayrport_publish", new { titleId, stateToken, audience = "Public" });
        Assert.Equal((true, ready.GetProperty("releaseId").GetGuid()),
            (published.GetProperty("isPublished").GetBoolean(), published.GetProperty("activeReleaseId").GetGuid()));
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
        using (var replaced = await SendAsync(Link(first), 0, Zip())) Assert.Equal(HttpStatusCode.NotFound, replaced.StatusCode);
        using (var outside = await SendAsync(second, 1, [1])) Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);

        api.Memberships.With(ConnectorApi.Team, ConnectorApi.Subject, WorkspaceRole.Viewer);
        using (var refused = await SendAsync(second, 0, Zip())) Assert.False(refused.IsSuccessStatusCode);
        Assert.Equal(0, await CountAsync(db => db.WorkUploads));
        api.Memberships.With(ConnectorApi.Team, ConnectorApi.Subject, WorkspaceRole.Member);

        await DbAsync(db => db.PendingVersions.ExecuteUpdateAsync(set => set.SetProperty(work => work.LinkEndsAt, DateTimeOffset.UtcNow)));
        using (var ended = await SendAsync(second, 0, Zip())) Assert.Equal(HttpStatusCode.NotFound, ended.StatusCode);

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
