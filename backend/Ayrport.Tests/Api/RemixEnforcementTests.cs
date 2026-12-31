using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Endpoints;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Format;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Format;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

/// <summary>Only the acceptance survives here. The source, live offer and copy feature are all absent.</summary>
internal static class AcceptedRemix
{
    public const string Credit = "From Ada’s Tide";

    public static async Task AddAsync(AyrportDbContext db, Guid id, string workspace)
    {
        db.RemixCopies.Add(new RemixCopy
        {
            WorkId = id, WorkspaceId = workspace, RequestId = Guid.NewGuid(), Recipient = "recipient",
            GrantId = Guid.NewGuid(), Grantor = "original", SourceWorkId = Guid.NewGuid(), ReleaseId = Guid.NewGuid(),
            Credit = Credit, Digest = new string('a', 64), TermsVersion = "1", Terms = "Free with credit",
            Components = ["text"], CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }
}

public sealed partial class CreatorMarketPostgresTests
{
    [PostgresFact]
    public async Task Remix_credit_and_free_publication_follow_the_title_through_replacement_and_restore()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        using var owner = people.As("owner");
        using var guest = people.Anonymous();
        var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, published: false);
        var original = db.Works.Local.Single().ActiveReleaseId!.Value;
        await AcceptedRemix.AddAsync(db, id, workspace);
        var titles = $"/api/workspaces/{workspace}/works";
        var path = $"{titles}/{id}";
        var live = await Read(await owner.PutAsJsonAsync(path + "/publication", PublicationBody.For(db.Works.Local.Single())));
        Assert.Equal((true, AcceptedRemix.Credit), (live.GetProperty("isPublished").GetBoolean(),
            live.GetProperty("remixCredit").GetString()));
        var studio = await Read(await owner.GetAsync(path));
        Assert.Equal(AcceptedRemix.Credit, studio.GetProperty("remixCredit").GetString());
        Assert.False(studio.GetProperty("creatorSales").GetBoolean());

        var details = new
        {
            stateToken = studio.GetProperty("stateToken").GetString(), audience = "Public", remixCredit = "Fake", supportUrl = "",
            download = false
        };
        foreach (var more in new[] { details with { supportUrl = "https://support.example.org" }, details with { download = true } })
            Assert.Equal(HttpStatusCode.Forbidden, (await owner.PutAsJsonAsync(path, more)).StatusCode);
        var updated = await Read(await owner.PutAsJsonAsync(path, details));
        Assert.Equal(AcceptedRemix.Credit, updated.GetProperty("remixCredit").GetString());
        var second = db.WorkReleases.Add(TestVersions.Release(id, TestVersions.Says(version: "1.1.0"))).Entity.Id;
        await db.SaveChangesAsync();
        foreach (var releaseId in new[] { second, original })
        {
            await Read(await owner.PutAsJsonAsync(path + "/active-release", new { releaseId }));
            var page = await Read(await guest.GetAsync($"/api/works/{id}"));
            Assert.Equal(AcceptedRemix.Credit, page.GetProperty("remixCredit").GetString());
            // It stays on this installation, so nobody gets its file, its editors neither.
            Assert.False(page.GetProperty("download").GetBoolean());
            foreach (var file in new[] { $"{path}/releases/{releaseId}/downloads", $"/api/works/{id}/downloads" })
                Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync(file, null)).StatusCode);
            foreach (var paid in new[] { true, false })
                Assert.Equal(HttpStatusCode.Forbidden, (await PriceAsync(owner, workspace, id, paid)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.PostAsJsonAsync($"/api/works/{id}/listing", new { action = "offer" })).StatusCode);
        Assert.Empty(calls);

        using var key = people.Host(KeyHolder).ClientFor(await TestKeys.MakeAsync(owner, workspace, AgentScopes.All));
        Assert.Equal(HttpStatusCode.NotFound, (await key.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await key.GetAsync(path + "/releases")).StatusCode);
        var stateToken = (await Read(await owner.GetAsync(path))).GetProperty("stateToken").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await key.PutAsJsonAsync(path + "/active-release",
            new { releaseId = second, stateToken })).StatusCode);
        Assert.Equal(original, await db.Works.Where(g => g.Id == id).Select(g => g.ActiveReleaseId).SingleAsync());
        Assert.Empty((await Read(await key.GetAsync(titles))).GetProperty("items").EnumerateArray());
        Assert.Empty((await Read(await key.GetAsync("/api/works"))).GetProperty("items").EnumerateArray());
        Assert.Equal(AcceptedRemix.Credit, (await Read(await guest.GetAsync("/api/works")))
            .GetProperty("items")[0].GetProperty("remixCredit").GetString());
    }
}

public sealed class RemixEnforcementTests : ConnectorWorkshop
{
    [PostgresFact]
    public async Task An_assistant_cannot_inspect_replace_or_read_any_version_even_if_it_knows_the_ids()
    {
        static object[] Files(string text, string version = "1.0.0") =>
            [new { path = "index.html", content = $"<p>{text}</p>" },
                new { path = "ayr.json", content = $$"""{ "version": "{{version}}" }""" }];
        var saved = await ReadyAsync(await Call("ayrport_save_artifact", new { title = "Evening", files = Files("The moon") }));
        var titleId = saved.GetProperty("titleId").GetGuid();
        var releaseId = saved.GetProperty("releaseId").GetGuid();
        await ReadyAsync(await Call("ayrport_save_artifact", new { titleId, files = Files("The sun", "1.1.0") }));
        var workId = Guid.Empty;
        await DbAsync(async db =>
        {
            workId = await PlayableWorks.SeedAsync(db, ConnectorApi.Team, WorkAudience.Public);
            await AcceptedRemix.AddAsync(db, titleId, ConnectorApi.Team);
            await AcceptedRemix.AddAsync(db, workId, ConnectorApi.Team);
        });
        Assert.Empty((await Call("ayrport_titles", new { })).GetProperty("items").EnumerateArray());
        await ConnectorApi.RefusalAsync(mcp, "ayrport_title", new { titleId });
        await ConnectorApi.RefusalAsync(mcp, "ayrport_read_version", new { titleId });
        await ConnectorApi.RefusalAsync(mcp, "ayrport_read_version", new { titleId, releaseId });
        await ConnectorApi.RefusalAsync(mcp, "ayrport_save_artifact", new { titleId, files = Files("A change", "1.2.0") });
        await DbAsync(async db =>
        {
            var stateToken = StateTokens.Of(await db.Works.SingleAsync(work => work.Id == titleId));
            await ConnectorApi.RefusalAsync(mcp, "ayrport_edit_title", new { titleId, stateToken, download = true });
            await ConnectorApi.RefusalAsync(mcp, "ayrport_publish", new { titleId, stateToken, releaseId, audience = "Unlisted" });
            Assert.False(await db.Works.AsNoTracking().Where(work => work.Id == titleId).Select(work => work.IsPublished).SingleAsync());
        });
        await ConnectorApi.RefusalAsync(mcp, "ayrport_play", new { workId });
        await ConnectorApi.RefusalAsync(mcp, "ayrport_read_version", new { titleId = workId, paths = new[] { "index.html" } });
        Assert.Equal(2, await CountAsync(db => db.WorkReleases.Where(r => r.WorkId == titleId)));
    }
}

public sealed class RemixProviderTests
{
    [PostgresFact]
    public async Task A_remix_refuses_the_AI_model_and_raw_uploads()
    {
        await using var api = await WorkMediaApi.StartAsync();
        var work = await api.CreateWorkAsync(WorkAudience.Private, published: false);
        var asks = $"/api/workspaces/{api.WorkspaceId}/works/{work}/draft/asks";
        await using var server = api.KeyServer(settings: new Dictionary<string, string?>(ScriptedAi.Settings) { ["Projects:Enabled"] = "true" });
        await using var host = server.WithWebHostBuilder(b => b.UseTestSubject(WorkMediaApi.Owner));
        using var client = host.CreateClient();
        Assert.True((await client.GetFromJsonAsync<JsonElement>(asks)).GetProperty("enabled").GetBoolean());

        async Task<HttpStatusCode> Upload()
        {
            using var file = new StreamContent(AyrBuilder.Work([])) { Headers = { ContentType = new(AyrFile.MediaType) } };
            return (await client.PostAsync($"/api/workspaces/{api.WorkspaceId}/uploads?work={work}", file)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.Accepted, await Upload());

        await api.DbAsync(db => AcceptedRemix.AddAsync(db, work, api.WorkspaceId));
        Assert.False((await client.GetFromJsonAsync<JsonElement>(asks)).GetProperty("enabled").GetBoolean());
        foreach (var ask in new object[]
                 {
                     new { kind = "change", brief = "A shore", revision = Guid.NewGuid(), releaseRevision = "1" },
                     new { kind = "picture", brief = "A shore", revision = Guid.NewGuid(), releaseRevision = "1", picture = new { shape = "wide" } }
                 })
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(asks, ask)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await Upload());
    }
}
