using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Delivery;
using Ayrport.Application.Asks;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Runtime.Ai;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Ayrport.Tests.Media.WorkMediaApi;

namespace Ayrport.Tests.Asks;

/// <summary>What people ask the AI model for in Studio, from their page: who may, what it costs, and what is left of it.</summary>
public sealed class AskEndpointsTests
{
    private static readonly object Content = new
    {
        files = new[]
        {
            new { path = "ayr.json", text = """{ "format": "1.0", "title": "A shore", "description": "A shore", "language": "en", "entry": "index.html" }""" },
            new { path = "index.html", text = "<p>A shore</p>\n" }
        }
    };

    private static AiAnswer Change(string note, params AskEdit[] edits) =>
        new(JsonSerializer.SerializeToElement(AskRunTests.Answer(note, edits), JsonSerializerOptions.Web), new AiUsage(300, 0, 100));

    /// <summary>Somebody who writes a title in Studio, with a model that answers as the test says.</summary>
    private sealed class Studio : IAsyncDisposable
    {
        public required Ayrport.Tests.Media.WorkMediaApi Api { get; init; }
        public required ScriptedAi Ai { get; init; }
        public required AyrportApiFactory Server { get; init; }
        public required IAsyncDisposable Host { get; init; }
        public required HttpClient Client { get; init; }
        public required string Url { get; init; }
        public Guid Revision { get; private set; }

        public static async Task<Studio> OpenAsync(ScriptedAi ai)
        {
            var api = await StartAsync(projects: true);
            var work = await api.CreateWorkAsync(WorkAudience.Team, published: false);
            var server = api.KeyServer(new(ScriptedAi.Settings) { ["Projects:Enabled"] = "true" });
            var host = server.WithWebHostBuilder(builder => builder.UseTestSubject(Owner).ConfigureTestServices(services =>
                // Tests start no workers but those that they need.
                services.AddSingleton<IAiClient>(ai).AddHostedService(provider => provider.GetRequiredService<AskQueue>())));
            var studio = new Studio
            {
                Api = api, Ai = ai, Server = server, Host = host, Client = host.CreateClient(), Url = $"/api/workspaces/{api.WorkspaceId}/works/{work}/draft/asks"
            };
            using var save = new HttpRequestMessage(HttpMethod.Put, studio.Url[..^5]) { Content = JsonContent.Create(new { content = Content, files = Array.Empty<string>() }) };
            save.Headers.Add("If-Ayrport-Release-Revision", "1");
            using var saved = await studio.Client.SendAsync(save);
            Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
            studio.Revision = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetGuid();
            return studio;
        }

        public Task<HttpResponseMessage> AskAsync(Guid? draft = null, string release = "1", string? model = "large", HttpClient? from = null) =>
            (from ?? Client).PostAsJsonAsync(Url, new { kind = "Change", brief = "Make it a bay", revision = draft ?? Revision, releaseRevision = release, model });

        public async Task<Guid> BeginAsync()
        {
            using var response = await AskAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }

        public async Task<Ended> EndAsync(Guid ask)
        {
            Ended? ended = null;
            await UntilAsync(async () => (ended = new(await Client.GetFromJsonAsync<JsonElement>($"{Url}/{ask}"))).State != "Working");
            return ended!;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Host.DisposeAsync();
            await Server.DisposeAsync();
            await Api.DisposeAsync();
        }
    }

    [PostgresFact]
    public async Task An_editor_asks_the_workspace_pays_and_the_draft_is_only_theirs_to_change()
    {
        await using var studio = await Studio.OpenAsync(new(_ => Change("Now it is a bay.", new AskEdit("index.html", "shore", "bay"))));
        var (client, url) = (studio.Client, studio.Url);
        var settings = (await client.GetFromJsonAsync<JsonElement>("/api/config")).GetProperty("settings").GetProperty("ai");
        Assert.Equal(["plain", "large"], settings.GetProperty("models").EnumerateArray().Select(model => model.GetProperty("id").GetString()));
        Assert.All(settings.GetProperty("plan").EnumerateArray(), price => Assert.True(price.GetProperty("about").GetDecimal() > 0));
        var all = await client.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal((true, false, 0), (all.GetProperty("enabled").GetBoolean(), all.GetProperty("plays").GetBoolean(), all.GetProperty("asks").GetArrayLength()));
        Assert.Equal(["plain", "large"], all.GetProperty("change").EnumerateArray().Select(price => price.GetProperty("model").GetString()));

        var begun = await studio.BeginAsync();
        var done = await studio.EndAsync(begun);
        Assert.Equal(("Ready", "Now it is a bay.", 1200, 0.0024m), (done.State, done.Note, done.Units, done.Cost));
        var change = done.Whole.GetProperty("changes").EnumerateArray().Single(file => file.GetProperty("path").GetString() == "index.html");
        Assert.Equal(("<p>A shore</p>\n", "<p>A bay</p>\n"), (change.GetProperty("before").GetString(), change.GetProperty("after").GetString()));
        // The result was checked as a file. Nothing here can play it.
        Assert.Equal((0, 0), (done.Ask.GetProperty("test").GetProperty("errors").GetArrayLength(), done.Ask.GetProperty("test").GetProperty("screens").GetArrayLength()));
        Assert.Equal("large", Assert.Single(studio.Ai.Requests).Model!.Id);
        await UntilAsync(() => Task.FromResult(studio.Api.Accounts.Charged.Count > 0)); // once the result is stored
        var (hold, quantity) = Assert.Single(studio.Api.Accounts.Charged);
        Assert.Equal((studio.Api.WorkspaceId, "ayrport", Owner, "ai_tokens", 1200m), (hold.WorkspaceId, hold.Product, hold.AccountSub, hold.Meter, quantity));

        // The draft is as it was: the person's page takes the change over, and says so.
        Assert.Equal(studio.Revision, await studio.Api.DbAsync(db => db.WorkDrafts.Select(draft => draft.Revision).SingleAsync()));
        foreach (var outcome in new[] { "Kept", "Undone" })
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"{url}/{begun}/outcome", new { outcome })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"{url}/{Guid.NewGuid()}/outcome", new { outcome = "Kept" })).StatusCode);
        var listed = Assert.Single((await client.GetFromJsonAsync<JsonElement>(url)).GetProperty("asks").EnumerateArray()).GetProperty("ask");
        Assert.Equal("Undone", listed.GetProperty("outcome").GetString());
        Assert.Equal(1, listed.GetProperty("files").EnumerateArray().Single(file => file.GetProperty("path").GetString() == "index.html").GetProperty("added").GetInt32());

        // One at a time, and whoever stops one can go on at once.
        using var gate = new ManualResetEventSlim();
        studio.Ai.Reply = _ =>
        {
            gate.Wait(TimeSpan.FromSeconds(20));
            return Change("Too late.", new AskEdit("index.html", "shore", "lake"));
        };
        var slow = await studio.BeginAsync();
        await RefusedAsync(HttpStatusCode.Conflict, "ask-running", studio.AskAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{url}/{slow}")).StatusCode);
        Assert.Equal(("Failed", "stopped"), (await studio.EndAsync(slow)).Reason);
        gate.Set();

        // A failed one costs nothing and says why.
        studio.Ai.Reply = _ => throw new HttpRequestException("https://ai.example.test went away");
        var failed = await studio.EndAsync(await studio.BeginAsync());
        Assert.Equal(("Failed", 0), (failed.State, failed.Units));
        Assert.DoesNotContain("example.test", failed.Note);
        studio.Api.Accounts.UsageLeft = 0;
        var empty = await studio.EndAsync(await studio.BeginAsync());
        Assert.Equal((("Failed", "usage-limit"), 0), (empty.Reason, empty.Units));
        // The answer that was on its way when somebody stopped it is nobody's.
        var stopped = await studio.EndAsync(slow);
        Assert.Equal((("Failed", "stopped"), 0), (stopped.Reason, stopped.Units));
        Assert.Single(studio.Api.Accounts.Charged);
    }

    [PostgresFact]
    public async Task Only_people_who_write_the_title_ask_and_only_about_the_draft_that_they_see()
    {
        await using var studio = await Studio.OpenAsync(new(_ => throw new InvalidOperationException("Nobody asks the model.")));
        await RefusedAsync(HttpStatusCode.Conflict, "draft-conflict", studio.AskAsync(draft: Guid.NewGuid()));
        await RefusedAsync(HttpStatusCode.Conflict, "draft-conflict", studio.AskAsync(release: "2"));
        await RefusedAsync(HttpStatusCode.BadRequest, null, studio.AskAsync(model: "secret-model"));
        // Three at once for one person, in all their titles.
        var titles = new List<Guid>();
        for (var title = 0; title < 2 * StartAskCommandHandler.AtOnce; title++) titles.Add(await studio.Api.CreateWorkAsync(WorkAudience.Team, published: false));
        var now = DateTimeOffset.UtcNow;
        var begun = await Task.WhenAll(titles.Select(id => studio.Api.DbAsync(db => new Ayrport.Infrastructure.Works.AskStore(db, TimeProvider.System)
            .StartAsync(new(Guid.NewGuid(), id, Owner, AskKind.Change, "Something", "plain", now, now.AddMinutes(7)), StartAskCommandHandler.AtOnce))));
        Assert.Equal((StartAskCommandHandler.AtOnce, StartAskCommandHandler.AtOnce), (begun.Count(start => start == AskStart.Begun), begun.Count(start => start == AskStart.PersonBusy)));
        await RefusedAsync(HttpStatusCode.Conflict, "ask-running", studio.AskAsync());
        await studio.Api.DbAsync(db => db.WorkAsks.ExecuteDeleteAsync());
        // Without a model there is nothing to ask.
        using (var off = await studio.Api.GetAsync(studio.Url, Owner))
            Assert.False((await off.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("enabled").GetBoolean());
        studio.Api.Accounts.PlanFeatures.Clear();
        await RefusedAsync(HttpStatusCode.PaymentRequired, "feature-not-included", studio.AskAsync());

        // Only for people in the app, and for a viewer it isn't there.
        var key = await TestKeys.MakeAsync(studio.Client, studio.Api.WorkspaceId, AgentScopes.Read, AgentScopes.Write);
        using (var program = studio.Server.ClientFor(key)) await RefusedAsync(HttpStatusCode.Forbidden, "insufficient-scope", studio.AskAsync(from: program));
        studio.Api.Accounts.Join(studio.Api.WorkspaceId, Owner, WorkspaceRole.Viewer);
        var one = $"{studio.Url}/{Guid.NewGuid()}";
        foreach (var hidden in new[] { studio.Url, one }) Assert.Equal(HttpStatusCode.NotFound, (await studio.Client.GetAsync(hidden)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await studio.Client.DeleteAsync(one)).StatusCode);
        await RefusedAsync(HttpStatusCode.NotFound, "not-found", studio.AskAsync());
        Assert.Empty(studio.Ai.Requests);
    }

    [Fact]
    public void A_request_says_what_somebody_wants_and_where()
    {
        var good = new StartAskCommand(Owner, "ws", Guid.NewGuid(), AskKind.Change, "Move it", Guid.NewGuid(), "1", null, new("phone", 50, 80), new("index.html", 2, 2));
        var validator = new StartAskCommandValidator();
        Assert.True(validator.Validate(good).IsValid);
        Assert.True(validator.Validate(good with { Kind = AskKind.Make, Brief = "", Point = null, Open = new("index.html") }).IsValid);
        foreach (var bad in new[]
                 {
                     good with { Brief = " " }, good with { Brief = null! }, good with { Brief = new string('a', StartAskCommandValidator.MaxBrief + 1) },
                     good with { Brief = "password: abc" }, good with { Brief = "{\"apiKey\":\"example\"}" }, good with { Kind = (AskKind)9 },
                     good with { Point = new("tablet", 1, 1) }, good with { Point = new("wide", 101, 0) }, good with { Point = new("wide", double.NaN, 0) },
                     good with { Open = new("../index.html") }, good with { Open = new("a\nb.html") }, good with { Open = new("index.html", 2) },
                     good with { Open = new("index.html", 3, 2) }, good with { Open = new("index.html", 0, 2) }
                 })
            Assert.False(validator.Validate(bad).IsValid, bad.ToString());
    }

    [PostgresFact]
    public async Task One_that_nobody_works_on_any_more_makes_room_and_only_so_many_are_kept()
    {
        await using var api = await StartAsync();
        var work = await api.CreateWorkAsync(WorkAudience.Team, published: false);
        var now = DateTimeOffset.UtcNow;
        Task<T> Asks<T>(Func<IAskStore, Task<T>> action) => api.DbAsync(db => action(new Ayrport.Infrastructure.Works.AskStore(db, TimeProvider.System)));
        NewAsk New(DateTimeOffset at, DateTimeOffset until) => new(Guid.NewGuid(), work, Owner, AskKind.Change, "Something", "plain", at, until);

        var lost = New(now.AddMinutes(-10), now.AddMinutes(-3));
        Assert.Equal(AskStart.Begun, await Asks(asks => asks.StartAsync(lost, 3)));
        Assert.True(await Asks(asks => asks.StepAsync(lost.Id, AskStep.Playing, 5, lost.AliveUntil)));
        Assert.Equal((AskState.Failed, "interrupted", 0), (await Asks(asks => asks.FindAsync(work, lost.Id))) is { Ask: var over } ? (over.State, over.Code, over.Units) : default);
        // Of two at once, one begins.
        var next = Enumerable.Range(0, 4).Select(_ => New(now, now.AddMinutes(7))).ToArray();
        Assert.Single(await Task.WhenAll(next.Select(ask => Asks(asks => asks.StartAsync(ask, 3)))), start => start == AskStart.Begun);
        // Its run may still go on. What that has cost isn't the person's.
        Assert.False(await Asks(asks => asks.StepAsync(lost.Id, AskStep.Playing, 5, now.AddMinutes(7))));
        Assert.False(await Asks(asks => asks.ReadyAsync(lost.Id, new("Late.", null, [], null), 5)));
        Assert.False(await Asks(asks => asks.StoppedAsync(lost.Id)));
        Assert.Equal(0, (await Asks(asks => asks.FindAsync(work, lost.Id)))!.Ask.Units);

        // Unless they stop it themselves: then it is what the model had answered at its last step, from the first moment.
        var running = (await Asks(asks => asks.ListAsync(work))).Single(ask => ask.State == AskState.Working);
        Assert.True(await Asks(asks => asks.StepAsync(running.Id, AskStep.Repairing, 7, now.AddMinutes(7))));
        Assert.True(await Asks(asks => asks.FailAsync(running.Id, IAskStore.Stopped, "Stopped.")));
        Assert.True(await Asks(asks => asks.StoppedAsync(running.Id)));
        Assert.Equal(7, (await Asks(asks => asks.FindAsync(work, running.Id)))!.Ask.Units);

        await api.DbAsync(db => db.WorkAsks.ExecuteUpdateAsync(set => set.SetProperty(ask => ask.State, AskState.Ready)));
        await api.DbAsync(async db =>
        {
            db.WorkAsks.AddRange(Enumerable.Range(1, IAskStore.Kept).Select(minute => new WorkAskRecord
            {
                Id = Guid.NewGuid(), WorkId = work, Subject = Owner, Kind = AskKind.Plan, State = AskState.Ready, Brief = "Old", Model = "plain", CreatedAt = now.AddHours(-1).AddMinutes(-minute)
            }));
            await db.SaveChangesAsync();
        });
        var last = New(now.AddMinutes(1), now.AddMinutes(8));
        Assert.Equal(AskStart.Begun, await Asks(asks => asks.StartAsync(last, 3)));
        var kept = await Asks(asks => asks.ListAsync(work));
        Assert.Equal((IAskStore.Kept, last.Id), (kept.Count, kept[^1].Id));
    }

    private sealed record Ended(JsonElement Whole)
    {
        public JsonElement Ask => Whole.GetProperty("ask");
        public (string State, string? Code) Reason => (State, Ask.GetProperty("code").GetString());
        public string State => Ask.GetProperty("state").GetString()!;
        public string Note => Ask.GetProperty("note").GetString()!;
        public long Units => Ask.GetProperty("units").GetInt64();
        public decimal Cost => Whole.GetProperty("costUsd").GetDecimal();
    }

    internal static async Task UntilAsync(Func<Task<bool>> holds)
    {
        for (var tries = 0; tries < 40; tries++)
        {
            if (await holds()) return;
            await Task.Delay(250);
        }
        Assert.Fail("It didn't come to its end.");
    }

    private static async Task RefusedAsync(HttpStatusCode status, string? type, Task<HttpResponseMessage> request)
    {
        using var response = await request;
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(status == response.StatusCode, $"{response.StatusCode}: {body}");
        if (type is not null) Assert.Equal(type, JsonSerializer.Deserialize<JsonElement>(body).GetProperty("type").GetString());
    }
}
