using System.Net;
using System.Net.Http.Json;
using Ayrport.Api.MediaJobs;
using Ayrport.Api.Suggestions;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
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
            GameId = id, WorkspaceId = workspace, RequestId = Guid.NewGuid(), Recipient = "recipient",
            GrantId = Guid.NewGuid(), Grantor = "original", SourceGameId = Guid.NewGuid(), ReleaseId = Guid.NewGuid(),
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
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Evening");
        var original = db.Games.Local.Single().ActiveReleaseId!.Value;
        await AcceptedRemix.AddAsync(db, id, workspace);
        var titles = $"/api/workspaces/{workspace}/games";
        var path = $"{titles}/{id}";
        var studio = await Read(await owner.GetAsync(path));
        Assert.Equal(AcceptedRemix.Credit, studio.GetProperty("remixCredit").GetString());
        Assert.False(studio.GetProperty("creatorSales").GetBoolean());

        var details = new
        {
            title = "Evening", description = "New", stateToken = studio.GetProperty("stateToken").GetString(),
            audience = "Public",
            remixCredit = "Fake", supportUrl = ""
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PutAsJsonAsync(path,
            details with { supportUrl = "https://support.example.org" })).StatusCode);
        var updated = await Read(await owner.PutAsJsonAsync(path, details));
        Assert.Equal(AcceptedRemix.Credit, updated.GetProperty("remixCredit").GetString());
        var second = Guid.NewGuid();
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = second, GameId = id, CreatedAt = DateTimeOffset.UtcNow, ValidatedAt = DateTimeOffset.UtcNow,
            Sha256 = new string('a', 64), IsValidated = true, StorageKey = $"releases/{second:N}",
            ArtifactJson = Ayrport.Application.Works.ArtifactOutput.DefaultManifest
        });
        await db.SaveChangesAsync();
        foreach (var releaseId in new[] { second, original })
        {
            await Read(await owner.PutAsJsonAsync(path + "/active-release", new { releaseId }));
            var page = await Read(await guest.GetAsync($"/api/games/{id}"));
            Assert.Equal(AcceptedRemix.Credit, page.GetProperty("remixCredit").GetString());
            Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"{path}/releases/{releaseId}/package")).StatusCode);
            foreach (var paid in new[] { true, false })
                Assert.Equal(HttpStatusCode.Forbidden, (await PriceAsync(owner, workspace, id, paid)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.PostAsJsonAsync($"/api/games/{id}/listing", new { action = "offer" })).StatusCode);
        Assert.Empty(calls);

        using var key = people.Host(KeyHolder).ClientFor(await TestKeys.MakeAsync(owner, workspace, AgentScopes.All));
        Assert.Equal(HttpStatusCode.NotFound, (await key.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await key.GetAsync(path + "/releases")).StatusCode);
        var stateToken = (await Read(await owner.GetAsync(path))).GetProperty("stateToken").GetString();
        Assert.Equal(HttpStatusCode.NotFound, (await key.PutAsJsonAsync(path + "/active-release",
            new { releaseId = second, stateToken })).StatusCode);
        Assert.Equal(original, await db.Games.Where(g => g.Id == id).Select(g => g.ActiveReleaseId).SingleAsync());
        Assert.Empty((await Read(await key.GetAsync(titles))).GetProperty("items").EnumerateArray());
        Assert.Empty((await Read(await key.GetAsync("/api/works"))).GetProperty("items").EnumerateArray());
        Assert.Equal(AcceptedRemix.Credit, (await Read(await guest.GetAsync("/api/works")))
            .GetProperty("items")[0].GetProperty("remixCredit").GetString());
    }

    [PostgresFact]
    public async Task A_game_has_credit_even_without_work_metadata_and_cannot_export_a_zip()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        using var owner = people.As("owner");
        using var guest = people.Anonymous();
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, published: false);
        var game = db.Games.Local.Single();
        await AcceptedRemix.AddAsync(db, id, workspace);
        var path = $"/api/workspaces/{workspace}/games/{id}";
        var live = await Read(await owner.PutAsJsonAsync(path + "/publication", PublicationBody.For(game)));
        Assert.Equal(AcceptedRemix.Credit, live.GetProperty("remixCredit").GetString());
        var page = await Read(await guest.GetAsync($"/api/games/{id}"));
        Assert.Equal(AcceptedRemix.Credit, page.GetProperty("remixCredit").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"{path}/releases/{game.ActiveReleaseId}/package")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PriceAsync(owner, workspace, id, paid: false)).StatusCode);
        Assert.Empty(calls);
    }
}

public sealed class RemixEnforcementTests : ConnectorWorkshop
{
    [PostgresFact]
    public async Task An_assistant_cannot_inspect_replace_or_read_any_version_even_if_it_knows_the_ids()
    {
        static object[] Files(string text) => [new { path = "index.html", content = $"<p>{text}</p>" }];
        var saved = await ReadyAsync(await Call("ayrport_save_artifact", new { title = "Evening", files = Files("The moon") }));
        var titleId = saved.GetProperty("titleId").GetGuid();
        var releaseId = saved.GetProperty("releaseId").GetGuid();
        await ReadyAsync(await Call("ayrport_save_artifact", new { titleId, files = Files("The sun") }));
        var gameId = Guid.Empty;
        await DbAsync(async db =>
        {
            gameId = await PlayableGames.SeedAsync(db, ConnectorApi.Team, GameAudience.Public);
            await AcceptedRemix.AddAsync(db, titleId, ConnectorApi.Team);
            await AcceptedRemix.AddAsync(db, gameId, ConnectorApi.Team);
        });
        Assert.Empty((await Call("ayrport_titles", new { })).GetProperty("items").EnumerateArray());
        await ConnectorApi.RefusalAsync(mcp, "ayrport_title", new { titleId });
        await ConnectorApi.RefusalAsync(mcp, "ayrport_read_version", new { titleId });
        await ConnectorApi.RefusalAsync(mcp, "ayrport_read_version", new { titleId, releaseId });
        await ConnectorApi.RefusalAsync(mcp, "ayrport_save_artifact", new { titleId, files = Files("A change") });
        await ConnectorApi.RefusalAsync(mcp, "ayrport_play", new { gameId });
        await ConnectorApi.RefusalAsync(mcp, "ayrport_read_version", new { titleId = gameId, paths = new[] { "index.html" } });
        Assert.Equal(2, await CountAsync(db => db.GameReleases.Where(r => r.GameId == titleId)));
    }
}

public sealed class RemixProviderTests
{
    [PostgresFact]
    public async Task A_remix_refuses_suggestions_raw_builds_and_media_including_an_already_queued_job()
    {
        await using var api = await GameMediaApi.StartAsync();
        var game = await api.CreateGameAsync(GameAudience.Private, published: false);
        var path = $"/api/workspaces/{api.WorkspaceId}/games/{game}";
        var suggestions = path + "/draft/assistant";
        var jobs = path + "/media-jobs";
        const string media = "StudioMedia:Jobs:";
        var settings = new Dictionary<string, string?>
        {
            ["Projects:Enabled"] = "true", ["StudioMedia:Enabled"] = "true",
            [media + "Enabled"] = "true", [media + "Workspaces:0"] = api.WorkspaceId, [media + "ApiKey"] = "not-used",
            [media + "Model"] = "licensed", [media + "Disclosure"] = "For testing",
            [media + "Endpoint"] = "https://gateway.example.test/render", [media + "MaxCostMicros"] = "100",
            ["Suggestions:Enabled"] = "true", ["Suggestions:Provider"] = "Example", ["Suggestions:Model"] = "mock",
            ["Suggestions:Token"] = new string('a', 40), ["Suggestions:Endpoint"] = "https://example.test/runs",
            ["Suggestions:MaxCostMicros"] = "100",
            ["Suggestions:Workspaces:0"] = api.WorkspaceId, ["Suggestions:Disclosure"] = "For testing"
        };
        foreach (var scope in new[] { "Installation", "Workspace", "Person" })
        {
            settings[$"{media}{scope}:Concurrent"] = settings[$"Suggestions:{scope}:Concurrent"] = "1";
            settings[$"{media}{scope}:Requests"] = settings[$"Suggestions:{scope}:Requests"] = "10";
            settings[$"ProviderBudget:{scope}Micros"] = settings[$"{media}{scope}:CostMicros"] = "1000";
            settings[$"Suggestions:{scope}:Tokens"] = "65536";
        }
        await using var server = api.KeyServer(settings: settings);
        await using var host = server.WithWebHostBuilder(b => b.UseTestSubject(GameMediaApi.Owner));
        using var client = host.CreateClient();
        var text = await client.GetFromJsonAsync<Capability>(suggestions);
        var image = await client.GetFromJsonAsync<MediaOffers>(jobs);
        Assert.False(text!.Enabled);
        Assert.True(image!.Capability.Enabled);
        var input = new MediaRequest(Guid.NewGuid(), image.Capability.Notice!, true, "A shore", Rights: true);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync(jobs, input)).StatusCode);

        // Simulate stale capabilities and a queued request from an older service.
        await api.DbAsync(db => AcceptedRemix.AddAsync(db, game, api.WorkspaceId));
        Assert.False((await client.GetFromJsonAsync<Capability>(suggestions))!.Enabled);
        Assert.False((await client.GetFromJsonAsync<MediaOffers>(jobs))!.Capability.Enabled);
        var prompt = new SuggestionRequest(Guid.NewGuid(), Guid.NewGuid(), "1", text.Notice ?? "", "A shore", [new Selection("index.html")]);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(suggestions, prompt)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(jobs, input)).StatusCode);
        using var upload = new ByteArrayContent([1, 2, 3]);
        upload.Headers.ContentType = new("application/zip");
        client.DefaultRequestHeaders.Add("Ayrport-Release-Schema", "3");
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(path + "/uploads", upload)).StatusCode);
        await using var scopeForWorker = host.Services.CreateAsyncScope();
        var worker = scopeForWorker.ServiceProvider.GetRequiredService<MediaJobRunner>();
        var claim = await worker.ClaimAsync(default);
        Assert.NotNull(claim);
        Assert.Null(await worker.DispatchAsync(claim, default));
        var row = await api.DbAsync(db => db.Set<MediaJob>().SingleAsync());
        Assert.False(row.Dispatched);
        Assert.Null(row.Prompt);
    }
}
