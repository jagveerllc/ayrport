using System.Net;
using System.Net.Http.Json;
using Ayrport.Api;
using Ayrport.Api.Storage;
using Ayrport.Application.Discussion;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Ayrport.Tests.Api;

public sealed class InstanceSwitchTests
{
    [Fact]
    public async Task PrivateCatalogCannotBeBrowsedOrLaunchedAnonymously()
    {
        await using var app = new AyrportApiFactory(new() { ["Features:publicAccess"] = "false" },
            configure: builder => builder.UseTestSubject(null));
        using var client = app.CreateClient();
        var game = $"/api/games/{Guid.NewGuid()}";
        foreach (var path in new[] { "/api/games?q=test", "/api/stories", "/api/remixes", "/api/explore", "/api/explore/daily", "/api/jams", game,
            $"{game}/media/{Guid.NewGuid()}/cover", game + "/comments" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(game + "/launch", null)).StatusCode);
        using var report = await client.PostAsJsonAsync("/api/reports", new { kind = "profile", id = "member" });
        Assert.Equal(HttpStatusCode.Unauthorized, report.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/config")).StatusCode);
    }

    [Fact]
    public async Task DisabledActionsDoNotReachStorageOrOpenTheCatalogAndConnector()
    {
        await using var app = new AyrportApiFactory(new()
        {
            ["Features:discovery"] = "false", ["Features:publishing"] = "false",
            ["Features:apiKeys"] = "false",
            ["Features:delivery"] = "false", ["Features:mcp"] = "false", ["Features:connectors"] = "false"
        }, configure: builder => builder.UseTestSubject("player"));
        using var client = app.CreateClient();
        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/workspaces/personal/api-keys",
            new { name = "Denied" })).StatusCode);
        foreach (var route in new[] { "/api/games", $"/api/games/{id}", "/api/explore", "/.well-known/oauth-protected-resource" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(route)).StatusCode);
        Assert.Contains((await client.PostAsync("/mcp", null)).StatusCode,
            new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/games/{id}/launch", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"/api/games/{id}/services",
            new { method = "player.get", payload = new { } })).StatusCode);
        var response = await client.PutAsJsonAsync($"/api/workspaces/personal/games/{id}/publication", new { published = true });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>What an operator turns off during an attack is everything new that others would see, comments included.</summary>
    [Fact]
    public async Task Publishing_off_also_stops_comments_and_shared_collections()
    {
        await using var app = new AyrportApiFactory(new() { ["Features:publishing"] = "false" },
            configure: builder => builder.UseTestSubject("player"));
        using var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"/api/games/{Guid.NewGuid()}/comments",
            new { clientRequestId = Guid.NewGuid(), text = "Hello" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"/api/collections/{Guid.NewGuid()}",
            new { title = "Mine", introduction = "", visibility = "public", entries = Array.Empty<object>(), revision = 0 })).StatusCode);
    }

    /// <summary>Comments go with the title that nobody can open. Taking one down stays possible: it gets as far as the database.</summary>
    [Fact]
    public async Task Delivery_off_also_closes_comments_but_not_their_removal()
    {
        await using var app = new AyrportApiFactory(new() { ["Features:delivery"] = "false" },
            configure: builder => builder.UseTestSubject("player"));
        await using var scope = app.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var game = Guid.NewGuid();
        foreach (IRequest<DiscussionResult> request in new IRequest<DiscussionResult>[]
        {
            new ReadCommentsQuery(game, "player", null, null, 20), new ChangeDiscussionCommand(game, "player", new LikeComment(game, true))
        })
            Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => sender.Send(request))).Status);
        foreach (CommentAction action in new CommentAction[] { new WithdrawComment(game), new HideComment(game, true) })
            Assert.IsNotType<RuleException>(await Record.ExceptionAsync(() =>
                sender.Send(new ChangeDiscussionCommand(game, "player", action))));
    }

    [Fact]
    public async Task Delivery_off_also_closes_discovery_and_continue_routes_without_storage_access()
    {
        await using var app = new AyrportApiFactory(new() { ["Features:delivery"] = "false" },
            configure: builder => builder.UseTestSubject("player"));
        using var client = app.CreateClient();
        foreach (var route in new[] { "/api/games", "/api/stories", "/api/explore", "/api/explore/daily", "/api/jams", "/api/continue",
            "/api/me/recent-games" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(route)).StatusCode);
    }

    [Fact]
    public void DisabledProcessingNeverDispatchesJobsAndKeepsWorkerRole()
    {
        var host = Host.CreateEmptyApplicationBuilder(null);
        var settings = host.Configuration;
        settings["Storage:Mode"] = "gcs";
        settings["Processing:Mode"] = "job";
        settings["Processing:WorkerEnabled"] = "true";
        settings["Features:processing"] = "false";
        var services = new ServiceCollection().AddAyrportStorage(settings, host.Environment,
            InstanceConfigurationReader.ReadProduct(settings, "ayrport", "processing"));
        Assert.True(ProcessingOptions.IsWorker(settings));
        Assert.DoesNotContain(services, s => s.ServiceType == typeof(IHostedService));
    }
}
