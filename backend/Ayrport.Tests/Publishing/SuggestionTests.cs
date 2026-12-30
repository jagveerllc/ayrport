using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Api.Suggestions;
using Ayrport.Application.Players;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Ayrport.Tests.Media.GameMediaApi;

namespace Ayrport.Tests.Publishing;

public sealed class SuggestionTests
{
    private const string Index = "index.html";
    private static readonly object Content = new
    {
        kit = "artifact-v1", recipe = "static-v1",
        files = new[] { new { path = Index, text = "A shore🚢 hidden" }, new { path = "extra.md", text = "secret=abc" } }
    };

    private static SuggestionRequest Ask(Guid revision, string notice) =>
        new(Guid.NewGuid(), revision, "1", notice, "Change the setting", [new Selection(Index, 0, 7)]);

    [Fact]
    public void Only_valid_unique_ranges_of_saved_source_are_visible()
    {
        var request = Ask(Guid.NewGuid(), "v1");
        var project = JsonSerializer.SerializeToElement(Content);
        Assert.Equal("A shore", Assert.Single(AssistantContract.Select(project, request)!).Text);
        foreach (var invalid in new Selection[] { new(Index, 0, 8), new(Index, 1), new(Index, -1, 2),
                     new(Index, 0, 555), new("extra.md"), new("absent.md"), null! })
            Assert.Null(AssistantContract.Select(project, request with { Files = [invalid] }));
        Assert.Null(AssistantContract.Select(project, request with { Files = [new(Index), new(Index)] }));
        Assert.Null(AssistantContract.Select(project, request with { Brief = "password: abc" }));
        Assert.Null(AssistantContract.Select(project, request with { Brief = "{\"apiKey\":\"example\"}" }));
        var run = new BrokerRequest(request.RequestId, request.Revision, "1", DateTime.UtcNow, request.Brief,
            AssistantContract.Select(project, request)!, AssistantContract.MaximumTokens, "Example", "mock", 100);
        var reply = new BrokerReply(run.RequestId, run.Revision, "Changed", [new(Index, "Ocean")], 10, 4);
        Assert.True(AssistantContract.Valid(run, reply));
        Assert.False(AssistantContract.Valid(run, reply with { Edits = [new("extra.md", "oops")] }));
        Assert.False(AssistantContract.Valid(run, reply with { Edits = [new(Index, "a"), new(Index, "b")] }));
        Assert.False(AssistantContract.Valid(run, reply with { OutputTokens = 8193 }));
        Assert.False(AssistantContract.Valid(run, reply with { Revision = Guid.NewGuid() }));
    }

    private sealed class Fake : IAssistantGateway
    {
        public int Calls { get; private set; }
        public Guid Run { get; private set; }
        public Task<BrokerReply?> ProposeAsync(BrokerRequest request, CancellationToken ct)
        {
            Calls++;
            Run = request.RequestId;
            Assert.Equal(("Example", "mock", 100L), (request.Provider, request.Model, request.MaximumMicros));
            Assert.Equal("A shore", Assert.Single(request.Files).Text);
            if (Calls > 1) throw new OperationCanceledException("Sensitive details");
            return Task.FromResult<BrokerReply?>(new(request.RequestId, request.Revision,
                "Changed the setting", [new(Index, "A bay")], 30, 10));
        }
    }

    [PostgresFact]
    public async Task Only_editors_can_request_a_scoped_proposal_and_timeouts_never_retry()
    {
        await using var api = await StartAsync(projects: true);
        var game = await api.CreateGameAsync(GameAudience.Team, published: false);
        var path = $"/api/workspaces/{api.WorkspaceId}/games/{game}/draft";
        var url = path + "/assistant";
        using var off = await api.GetAsync(url, Owner);
        Assert.False((await off.Content.ReadFromJsonAsync<Capability>())!.Enabled);
        var settings = new Dictionary<string, string?>
        {
            ["Projects:Enabled"] = "true", ["GameDelivery:Enabled"] = "true",
            ["GameDelivery:RootDomain"] = "games.example.test", ["GameDelivery:Scheme"] = "https",
            ["GameDelivery:AppOrigin"] = "https://app.example.test", ["Suggestions:Provider"] = "Example",
            ["Suggestions:Enabled"] = "true", ["Suggestions:Model"] = "mock", ["Suggestions:Token"] = new string('a', 40),
            ["Suggestions:Endpoint"] = "https://example.test/runs", ["Suggestions:MaxCostMicros"] = "100",
            ["Suggestions:Workspaces:0"] = api.WorkspaceId, ["Suggestions:Disclosure"] = "For testing"
        };
        foreach (var scope in new[] { "Installation", "Workspace", "Person" })
        {
            settings[$"ProviderBudget:{scope}Micros"] = "200";
            settings[$"Suggestions:{scope}:Requests"] = "10";
            settings[$"Suggestions:{scope}:Tokens"] = "65536";
            settings[$"Suggestions:{scope}:Concurrent"] = "1";
        }

        var fake = new Fake();
        await using var server = api.KeyServer(settings: settings);
        await using var host = server.WithWebHostBuilder(builder => builder.UseTestSubject(Owner)
            .ConfigureTestServices(services => services.AddSingleton<IAssistantGateway>(fake)));
        using var client = host.CreateClient();
        using var save = new HttpRequestMessage(HttpMethod.Put, path)
        {
            Content = JsonContent.Create(new { content = Content, files = Array.Empty<string>() })
        };
        save.Headers.Add("If-Ayrport-Release-Revision", "1");
        using var saved = await client.SendAsync(save);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var revision = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetGuid();
        var offer = await client.GetFromJsonAsync<Capability>(url);
        Assert.NotEmpty(offer!.Notice!);
        var body = Ask(revision, offer.Notice!);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, body with { Notice = "old" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, body with { Revision = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url, body with { Files = [] })).StatusCode);
        Assert.Equal(0, fake.Calls);
        using var ok = await client.PostAsJsonAsync(url, body);
        Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
        Assert.NotEqual(body.RequestId, fake.Run);
        Assert.Equal("A bay", (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("edits")[0].GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, body)).StatusCode);
        using var failed = await client.PostAsJsonAsync(url, body with { RequestId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.GatewayTimeout, failed.StatusCode);
        Assert.DoesNotContain("Sensitive details", await failed.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync(url, body with { RequestId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(2, fake.Calls);
        Assert.Equal(200L, await api.DbAsync(db => db.Database.SqlQuery<long>($"""
            SELECT sum("CostMicros")::bigint AS "Value" FROM "ProviderReservations"
            """).SingleAsync()));
        api.Accounts.Publishing(api.WorkspaceId, _ => new(api.WorkspaceId, false, null));
        Assert.False((await client.GetFromJsonAsync<Capability>(url))!.Enabled);
        api.Accounts.Join(api.WorkspaceId, Owner, WorkspaceRole.Viewer);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(revision, await api.DbAsync(db => db.WorkDrafts.Select(d => d.Revision).SingleAsync()));
    }
}
