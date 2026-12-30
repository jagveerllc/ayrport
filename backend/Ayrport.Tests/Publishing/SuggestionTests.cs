using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Api.Suggestions;
using Ayrport.Application.Players;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.Ai;
using Jagveer.Platform.Runtime.Keys;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Ayrport.Tests.Media.GameMediaApi;

namespace Ayrport.Tests.Publishing;

public sealed class SuggestionTests
{
    [Fact]
    public void Only_selected_words_leave_and_the_checked_operation_preserves_untouched_words()
    {
        var content = JsonSerializer.SerializeToElement(new { edition = new { text = "Private  شمس\n\n", excerpt = "شمس" } });
        var input = new SuggestionRequest(Guid.NewGuid(), "poem", "rewrite", "", Guid.NewGuid(), null, "0",
            Start: 9, End: 12);
        var task = WritingTask.Prepare(input, content)!;
        Assert.DoesNotContain("Private", task.Question.Prompt);
        Assert.Contains("شمس", task.Question.Prompt);
        Assert.False(task.Question.Repair);
        Assert.Equal(2048, task.Question.MaxOutput);
        var proposed = JsonSerializer.SerializeToElement(new { safe = true, text = "نهر" });
        Assert.Single(task.Validate(proposed)!.Warnings);
        Assert.Null(WritingTask.Prepare(input with { Action = "breaks" }, content)!.Validate(proposed));
        Assert.Null(WritingTask.Prepare(input with { Action = "excerpt" }, content)!.Validate(proposed));
        Assert.Null(task.Validate(JsonSerializer.SerializeToElement(new { safe = true, text = "plain", path = "../" })));
        Assert.Null(task.Validate(JsonSerializer.SerializeToElement(new { safe = true, text = "<script>" })));
        Assert.Null(task.Validate(JsonSerializer.SerializeToElement(new { safe = false, text = "unsafe" })));
        var full = JsonSerializer.SerializeToElement(new { edition = new { text = new string('x', 65536) } });
        Assert.Null(WritingTask.Prepare(input, full)!.Validate(proposed));
    }

    [Fact]
    public void An_outline_has_two_endings_and_only_trusted_local_references()
    {
        var task = WritingTask.Prepare(new(Guid.NewGuid(), "story", "outline", "A forest", null, null, "0"), default)!;
        var scenes = new[] { "Path", "Home", "Brook" }.Select(title => new { title, text = title }).ToArray();
        string[] choices = ["Go home", "Go on"];
        var result = task.Validate(JsonSerializer.SerializeToElement(new { safe = true, scenes, choices }))!.Scenes!;
        Assert.Equal(3, result.Select(x => x.Id).Distinct().Count());
        Assert.Equal(result.Skip(1).Select(x => x.Id), result[0].Choices!.Select(x => x.Next));
        Assert.All(result.Skip(1), x => Assert.Null(x.Choices));
        Assert.Null(task.Validate(JsonSerializer.SerializeToElement(new { safe = true, scenes, choices, next = "outside" })));
    }

    [PostgresFact]
    public async Task Independent_connections_cannot_take_the_same_last_allowance()
    {
        await using var api = await StartAsync();
        var last = new ProviderLimit { Requests = 3, Concurrent = 2, Tokens = 100 };
        var wide = new ProviderLimit { Requests = 10, Concurrent = 5, Tokens = 1000 };
        Task<Admission> Reserve(string actor, string workspace, Guid id) => api.DbAsync(db =>
            new ProviderAdmission(db, NullLogger<ProviderAdmission>.Instance)
                .ReserveAsync(actor, workspace, "draft", id, 100, wide, wide, last, default));
        var results = await Task.WhenAll(Reserve("one", "a", Guid.NewGuid()), Reserve("one", "b", Guid.NewGuid()));
        var admitted = Assert.Single(results.Where(r => r.Receipt != null));
        Assert.Single(results.Where(r => r.RetryAfter > 0));
        await api.DbAsync(db => new PlayerDataEraser(db).EraseAsync(new PlayerDataScope("one", null)));
        Assert.True((await Reserve("one", "b", Guid.NewGuid())).RetryAfter > 0);
        await api.DbAsync(db => new ProviderAdmission(db, NullLogger<ProviderAdmission>.Instance)
            .SettleAsync(admitted.Receipt!, 0, default));
        var key = Guid.NewGuid();
        var next = await Reserve("one", "a", key);
        Assert.NotNull(next.Receipt);
        Assert.Equal(new Admission(null), await Reserve("one", "a", key));
        await api.DbAsync(db => db.Database.ExecuteSqlAsync($"""
            UPDATE "ProviderReservations" SET "Lease" = now() - interval '1 minute' WHERE "Receipt" = {next.Receipt}
            """));
        Assert.True((await Reserve("one", "a", Guid.NewGuid())).RetryAfter > 0);
        await api.DbAsync(db => new AccountEraser(new PlayerDataEraser(db)).EraseAsync("one", default));
        Assert.Equal(0L, await api.DbAsync(db => db.Database.SqlQuery<long>($"""
            SELECT count("Person") AS "Value" FROM "ProviderReservations"
            """).SingleAsync()));
    }

    private sealed class Fake : IAiClient
    {
        public int Calls;
        public Task<AiAnswer> AskAsync(AiRequest request, CancellationToken ct)
        {
            Calls++;
            Assert.False(request.Repair);
            Assert.Contains("A shore", request.Prompt);
            Assert.DoesNotContain("Hidden scene", request.Prompt);
            return Calls switch
            {
                1 => Task.FromResult(new AiAnswer(JsonSerializer.SerializeToElement(new { safe = true, text = "A bay" }),
                    new AiUsage(20, 5, 10))),
                2 => Task.FromResult(new AiAnswer(JsonSerializer.SerializeToElement(new { safe = true, text = "<script>" }),
                    new AiUsage(20, 0, 10))),
                _ => throw new TimeoutException("Sensitive details")
            };
        }
    }

    [PostgresFact]
    public async Task Only_editors_can_request_a_scoped_proposal_and_timeouts_never_retry()
    {
        await using var api = await StartAsync();
        var story = await api.CreateGameAsync(GameAudience.Team, published: false, story: true);
        var path = $"/api/workspaces/{api.WorkspaceId}/games/{story}/draft";
        var url = path + "/suggestions";
        var scenes = new[] { new { id = "a", text = "A shore" }, new { id = "b", text = "Hidden scene" } };
        using var save = await api.SendAsync(HttpMethod.Put, path, Owner,
            JsonContent.Create(new { content = new { story = new { scenes } } }));
        var revision = (await save.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetGuid();
        using var off = await api.GetAsync(url, Owner);
        Assert.False((await off.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("enabled").GetBoolean());

        var settings = new Dictionary<string, string?>
        {
            ["Ai:Provider"] = "OpenAI", ["Ai:Model"] = "fake", ["Ai:BaseUrl"] = "http://127.0.0.1:1",
            ["Suggestions:Enabled"] = "true", ["Suggestions:Actions:0"] = "scene",
            ["Suggestions:Workspaces:0"] = api.WorkspaceId, ["Suggestions:Disclosure"] = "For testing"
        };
        foreach (var scope in new[] { "Installation", "Workspace", "Person" })
        {
            settings[$"Suggestions:{scope}:Requests"] = "10";
            settings[$"Suggestions:{scope}:Tokens"] = "65536";
            settings[$"Suggestions:{scope}:Concurrent"] = "1";
        }
        var fake = new Fake();
        await using var server = api.KeyServer(settings: settings);
        await using var host = server.WithWebHostBuilder(builder => builder.UseTestSubject(Owner)
            .ConfigureTestServices(services => services.AddSingleton<IAiClient>(fake)));
        using var client = host.CreateClient();
        var offer = await client.GetFromJsonAsync<Capability>(url);
        Assert.NotEmpty(offer!.Notice!);
        var body = new SuggestionRequest(Guid.NewGuid(), "story", "scene", "", revision, null, "1", "a", Notice: offer.Notice);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, body with { Notice = "old" })).StatusCode);
        using var issued = await api.SendAsync(HttpMethod.Post, "/api/workspaces/media/api-keys", Owner,
            JsonContent.Create(new NewApiKey("Studio", [AgentScopes.Read, AgentScopes.Write], null)));
        using var key = server.ClientFor((await issued.Content.ReadFromJsonAsync<MadeApiKey>())!);
        Assert.False((await key.GetAsync(url)).IsSuccessStatusCode);
        Assert.False((await key.PostAsJsonAsync(url, body)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(url, body with { Action = "outline" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url, body with { SceneId = "other" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, body with { Revision = Guid.NewGuid() })).StatusCode);
        Assert.Equal(0, fake.Calls);
        // A second API replica shares admission receipts but has its own HTTP burst limiter.
        // Keep the rejections above separate so this tests the database and not the eight-call limit.
        await using var replica = server.WithWebHostBuilder(builder => builder.UseTestSubject(Owner)
            .ConfigureTestServices(services => services.AddSingleton<IAiClient>(fake)));
        using var writer = replica.CreateClient();
        using var ok = await writer.PostAsJsonAsync(url, body);
        Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
        Assert.Equal("A bay", (await ok.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await writer.PostAsJsonAsync(url, body)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await writer.PostAsJsonAsync(url, body with { RequestId = Guid.NewGuid() })).StatusCode);
        var timeout = body with { RequestId = Guid.NewGuid() };
        using var failed = await writer.PostAsJsonAsync(url, timeout);
        Assert.Equal(HttpStatusCode.GatewayTimeout, failed.StatusCode);
        Assert.DoesNotContain("Sensitive details", await failed.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await writer.PostAsJsonAsync(url, timeout)).StatusCode);
        Assert.Equal(1L, await api.DbAsync(db => db.Database.SqlQuery<long>($"""
            SELECT count("Lease") AS "Value" FROM "ProviderReservations"
            """).SingleAsync()));
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await writer.PostAsJsonAsync(url, body with { RequestId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(3, fake.Calls);
        Assert.Equal(32828L, await api.DbAsync(db => db.Database.SqlQuery<long>($"""
            SELECT sum("Tokens")::bigint AS "Value" FROM "ProviderReservations"
            """).SingleAsync()));
        api.Accounts.Join(api.WorkspaceId, Owner, WorkspaceRole.Viewer);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(revision, await api.DbAsync(db => db.WorkDrafts.Select(d => d.Revision).SingleAsync()));
    }
}
