using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.MediaJobs;
using Ayrport.Api.Storage;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Ayrport.Tests.Media.WorkMediaApi;

namespace Ayrport.Tests.Media;

public sealed partial class MediaJobTests
{
    [Fact]
    public void Private_pixels_only_cross_the_gateway_as_bounded_canvas_pngs()
    {
        var png = TestImages.Png(320, 180);
        Assert.Equal((320, 180), JobImage.Size(png));
        Assert.Null(JobImage.Size(TestImages.Jpeg(320, 180)));
        Assert.Null(JobImage.Size(TestImages.PngText(png, "author", "private")));
        Assert.Null(JobImage.Size(TestImages.PngBomb(400, 300)));
        Assert.Null(JobImage.Size([.. png, 0]));
        png[^1] ^= 1;
        Assert.Null(JobImage.Size(png));
    }

    [Fact]
    public async Task Gateway_sends_only_the_approved_fields_and_refuses_a_result_url()
    {
        var order = new MediaOrder(Guid.NewGuid(), "image", "licensed", 100, "A shore", null, null);
        var handler = new Handler();
        using var client = new HttpClient(handler);
        var gateway = new MediaGateway(client, new() { Endpoint = "https://gateway.example.test/render", ApiKey = "private" });
        await Assert.ThrowsAsync<JsonException>(() => gateway.SendAsync(order, default));
        Assert.Equal("Bearer private", handler.Authorization);
        Assert.Equal(JsonSerializer.Serialize(order, JsonSerializerOptions.Web), handler.Json);
    }

    private sealed class Handler : HttpMessageHandler
    {
        public string? Json;
        public string? Authorization;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Authorization = request.Headers.Authorization?.ToString();
            Json = await request.Content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { url = "https://example.test/result.png" }) };
        }
    }

    [PostgresFact]
    public async Task Competing_requests_cannot_spend_the_same_last_allowance()
    {
        await using var api = await StartAsync();
        await using var test = await Scenario.OpenAsync(api, costLimit: "100", concurrency: "2");
        var responses = await Task.WhenAll(test.SendAsync(test.Next()), test.SendAsync(test.Next()));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Accepted);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.TooManyRequests);
        await test.RunAsync();
        Assert.Single(test.Orders);
        Assert.Equal(25, await api.DbAsync(db => db.Set<MediaCharge>().Select(c => c.CostMicros).SingleAsync()));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await test.SendAsync(test.Next())).StatusCode);
    }

    [PostgresFact]
    public async Task Masked_edits_need_approval_and_current_access_and_cannot_publish()
    {
        await using var api = await StartAsync();
        await using var test = await Scenario.OpenAsync(api);
        var png = TestImages.Png(320, 180);
        var input = test.Next() with { Image = png, Mask = png };
        Assert.Equal(HttpStatusCode.Conflict, (await test.SendAsync(input with { Notice = "old" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await test.SendAsync(input with { Approved = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await test.SendAsync(input with { Rights = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await test.SendAsync(input with { Prompt = "client_secret: abc" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await test.SendAsync(input with { Mask = null })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await test.SendAsync(input with { Mask = TestImages.Png(321, 180) })).StatusCode);
        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["retained_bytes_mb"] = 1 });
        Assert.Equal(HttpStatusCode.PaymentRequired, (await test.SendAsync(input)).StatusCode);
        api.Accounts.Publish(api.WorkspaceId);
        var id = await test.QueueAsync(input);
        Assert.Equal(HttpStatusCode.Conflict, (await test.SendAsync(input)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await test.SendAsync(test.Next())).StatusCode);
        Assert.Equal(JobImage.Maximum, await test.BytesAsync());
        await test.RunAsync();
        var order = Assert.Single(test.Orders);
        Assert.Equal(png, order.Image);
        Assert.Equal(png, order.Mask);
        Assert.Equal("edit", order.Operation);
        Assert.Equal(100, order.MaxCostMicros);
        Assert.Equal("ready", await test.StateAsync(id));
        Assert.Equal(png.LongLength, await test.BytesAsync());
        Assert.Equal(png, await test.Client.GetByteArrayAsync($"{test.Url}/{id}/result"));

        api.Accounts.Join(api.WorkspaceId, Stranger, WorkspaceRole.Admin);
        await using var other = test.Server.WithWebHostBuilder(b => b.UseTestSubject(Stranger));
        using var editor = other.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await editor.GetAsync($"{test.Url}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await editor.GetAsync($"{test.Url}/{id}/result")).StatusCode);
        api.Accounts.Leave(api.WorkspaceId, Owner);
        Assert.Equal(HttpStatusCode.NotFound, (await test.Client.PostAsync($"{test.Url}/{id}/accept", null)).StatusCode);
        api.Accounts.Join(api.WorkspaceId, Owner, WorkspaceRole.Owner);
        (await test.Client.PostAsync($"{test.Url}/{id}/accept", null)).EnsureSuccessStatusCode();
        Assert.Equal("accepted", await test.StateAsync(id));
        Assert.False((await api.WorkAsync(test.Work)).IsPublished);
        Assert.False(await api.DbAsync(db => db.WorkMedia.AnyAsync()));
        await api.DbAsync(db => MediaJob.SweepAsync(db, DateTimeOffset.UtcNow.AddHours(25), default));
        Assert.Equal(0, await test.BytesAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await test.Client.GetAsync($"{test.Url}/{id}/result")).StatusCode);
    }

    [PostgresFact]
    public async Task Lost_receipt_after_cancel_stays_visible_and_blocks_until_guarded_reconciliation()
    {
        await using var api = await StartAsync();
        await using var test = await Scenario.OpenAsync(api);
        var id = await test.QueueAsync(test.Next());
        JobStatus? canceled = null;
        test.Answer = async order =>
        {
            using var response = await test.Client.PostAsync($"{test.Url}/{order.Id}/cancel", null);
            canceled = await response.Content.ReadFromJsonAsync<JobStatus>();
            throw new TimeoutException();
        };
        await test.RunAsync();
        Assert.True(canceled is { State: "canceled", ChargePending: true });
        var status = await test.Client.GetFromJsonAsync<JobStatus>($"{test.Url}/{id}");
        Assert.True(status!.ChargePending);
        Assert.Equal(0, await test.BytesAsync());

        using var reader = new StreamReader(typeof(MediaJobTests).Assembly.GetManifestResourceStream("MediaReconciliation.sql")!);
        var sql = (await reader.ReadToEndAsync()).Replace(":'job_id'", "@id").Replace(":'cost_micros'", "@cost");
        Task ReconcileAsync(Guid job, string cost) => api.DbAsync(async db =>
        {
            await db.Database.OpenConnectionAsync();
            await using var command = new NpgsqlCommand(sql, (NpgsqlConnection)db.Database.GetDbConnection());
            command.Parameters.AddWithValue("id", job.ToString("D"));
            command.Parameters.AddWithValue("cost", cost);
            await command.ExecuteNonQueryAsync();
        });
        await Assert.ThrowsAsync<PostgresException>(() => ReconcileAsync(id, "25")); // live lease
        await api.DbAsync(db => db.Set<MediaCharge>().Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Until, DateTimeOffset.UtcNow.AddMinutes(-1))));
        await Assert.ThrowsAsync<PostgresException>(() => ReconcileAsync(Guid.NewGuid(), "25"));
        await Assert.ThrowsAsync<PostgresException>(() => ReconcileAsync(id, "-1"));
        await Assert.ThrowsAsync<PostgresException>(() => ReconcileAsync(id, "101"));
        await ReconcileAsync(id, "25");
        await ReconcileAsync(id, "25");
        await Assert.ThrowsAsync<PostgresException>(() => ReconcileAsync(id, "26"));
        status = await test.Client.GetFromJsonAsync<JobStatus>($"{test.Url}/{id}");
        Assert.True(status is { State: "canceled", ChargePending: false });

        var outstanding = await test.QueueAsync(test.Next());
        await test.RunAsync();
        await api.DbAsync(db => MediaJob.SweepAsync(db, DateTimeOffset.UtcNow.AddDays(31), default));
        Assert.False(await api.DbAsync(db => db.Set<MediaJob>().AnyAsync()));
        var charge = await api.DbAsync(db => db.Set<MediaCharge>().SingleAsync());
        Assert.True(charge.Unconfirmed);
        Assert.Null(charge.Workspace);
        Assert.Equal(outstanding, charge.Id);
        using var blocked = await test.SendAsync(test.Next());
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Contains(outstanding.ToString("D"), await blocked.Content.ReadAsStringAsync());
    }

    [PostgresFact]
    public async Task Reclaim_before_dispatch_but_never_after_a_possible_charge()
    {
        await using var api = await StartAsync();
        await using var test = await Scenario.OpenAsync(api);
        var id = await test.QueueAsync(test.Next());
        await using var scope = test.Host.Services.CreateAsyncScope();
        var runner = scope.ServiceProvider.GetRequiredService<MediaJobRunner>();
        var stale = await runner.ClaimAsync(default);
        Assert.NotNull(stale);
        await test.ExpireLeaseAsync(id);
        var fresh = await runner.ClaimAsync(default);
        Assert.NotEqual(stale.LeaseId, fresh!.LeaseId);
        Assert.Null(await runner.DispatchAsync(stale, default));
        Assert.NotNull(await runner.DispatchAsync(fresh, default));
        await test.ExpireLeaseAsync(id);
        await test.RunAsync();
        Assert.Equal("uncertain", await test.StateAsync(id));
        Assert.Equal(0, await test.BytesAsync());
        Assert.Empty(test.Orders);
        var receipt = await api.DbAsync(db => db.Set<MediaCharge>().SingleAsync());
        Assert.True(receipt.Unconfirmed);
        Assert.Equal(100, receipt.CostMicros);
        await api.DbAsync(db => new AccountEraser(new PlayerDataEraser(db)).EraseAsync(Owner, default));
        Assert.False(await api.DbAsync(db => db.Set<MediaJob>().AnyAsync()));
        Assert.Null(await api.DbAsync(db => db.Set<MediaCharge>().Select(c => c.Person).SingleAsync()));
    }

    [PostgresFact]
    public async Task Late_results_cannot_override_cancellation_or_lost_access_and_unsafe_bytes_never_preview()
    {
        await using var api = await StartAsync();
        await using var test = await Scenario.OpenAsync(api);
        var first = await test.QueueAsync(test.Next());
        test.Answer = async order =>
        {
            (await test.Client.PostAsync($"{test.Url}/{first}/cancel", null)).EnsureSuccessStatusCode();
            return Scenario.Ok(order);
        };
        await test.RunAsync();
        Assert.Equal("canceled", await test.StateAsync(first));
        var second = await test.QueueAsync(test.Next());
        test.Answer = order =>
        {
            api.Accounts.Leave(api.WorkspaceId, Owner);
            return Task.FromResult(Scenario.Ok(order));
        };
        await test.RunAsync();
        api.Accounts.Join(api.WorkspaceId, Owner, WorkspaceRole.Owner);
        Assert.Equal("failed", await test.StateAsync(second));
        foreach (var safe in new[] { false, true })
        {
            var id = await test.QueueAsync(test.Next());
            test.Answer = order => Task.FromResult(safe
                ? Scenario.Ok(order) with { Image = "<svg/>"u8.ToArray() } : Scenario.Ok(order) with { Safe = false });
            await test.RunAsync();
            Assert.Equal("failed", await test.StateAsync(id));
            Assert.Equal(HttpStatusCode.NotFound, (await test.Client.GetAsync($"{test.Url}/{id}/result")).StatusCode);
        }
        Assert.Equal(0, await test.BytesAsync());
        var timeout = await test.QueueAsync(test.Next());
        test.Answer = _ => throw new TimeoutException("private");
        await test.RunAsync();
        Assert.Equal("uncertain", await test.StateAsync(timeout));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await test.SendAsync(test.Next())).StatusCode);
        Assert.Equal(0, await test.BytesAsync());
        Assert.False(await api.DbAsync(db => db.Set<MediaJob>().AnyAsync(j =>
            j.Prompt != null || j.Source != null || j.Mask != null || j.Candidate != null)));
    }

    private sealed class Scenario(WorkMediaApi api, Guid work) : IMediaGateway, IAsyncDisposable
    {
        public Guid Work => work;
        public string Url => $"/api/workspaces/{api.WorkspaceId}/works/{work}/media-jobs";
        public AyrportApiFactory Server { get; private set; } = null!;
        public WebApplicationFactory<Program> Host { get; private set; } = null!;
        public HttpClient Client { get; private set; } = null!;
        private MediaOffers offers = MediaOffers.Off;
        public List<MediaOrder> Orders { get; } = [];
        public Func<MediaOrder, Task<MediaReceipt>> Answer = order => Task.FromResult(Ok(order));
        public static MediaReceipt Ok(MediaOrder order) => new(order.Id, order.Model, true, 25, TestImages.Png(320, 180), Licensed: true);

        public static async Task<Scenario> OpenAsync(WorkMediaApi api, string costLimit = "1000", string concurrency = "1",
            bool clips = false)
        {
            var test = new Scenario(api, await api.CreateWorkAsync(WorkAudience.Team, published: false));
            test.version = await test.BytesAsync();
            const string prefix = "StudioMedia:Jobs:";
            var config = new Dictionary<string, string?>
            {
                ["Projects:Enabled"] = "true", ["StudioMedia:Enabled"] = "true", [prefix + "Enabled"] = "true",
                [prefix + "Workspaces:0"] = api.WorkspaceId, [prefix + "ApiKey"] = "not-used",
                [prefix + "Model"] = "licensed", [prefix + "Disclosure"] = "For testing",
                [prefix + "Endpoint"] = "https://gateway.example.test/render", [prefix + "MaxCostMicros"] = "100"
            };
            foreach (var scope in new[] { "Installation", "Workspace", "Person" })
            {
                config[$"ProviderBudget:{scope}Micros"] = costLimit;
                config[$"{prefix}{scope}:Concurrent"] = concurrency;
                config[$"{prefix}{scope}:Requests"] = "10";
                config[$"{prefix}{scope}:CostMicros"] = costLimit;
            }
            if (clips)
            {
                foreach (var action in new[] { "Audio", "Voice" })
                {
                    config[$"{prefix}{action}:Enabled"] = "true";
                    config[$"{prefix}{action}:Model"] = "studio-" + action;
                    config[$"{prefix}{action}:Disclosure"] = "Licensed test " + action;
                    config[$"{prefix}{action}:MaxCostMicros"] = action == "Voice" ? "80" : "50";
                }
                config[prefix + "Voice:Voices:0"] = "voice-1";
                config[prefix + "Voice:Languages:0"] = "en-US";
            }
            test.Server = api.KeyServer(settings: config);
            test.Host = test.Server.WithWebHostBuilder(b => b.UseTestSubject(Owner)
                .ConfigureTestServices(services => services.AddSingleton<IMediaGateway>(test)));
            test.Client = test.Host.CreateClient();
            var page = await test.Client.GetFromJsonAsync<JsonElement>(test.Url);
            test.offers = page.Deserialize<MediaOffers>(JsonSerializerOptions.Web)!;
            Assert.NotEmpty(test.offers.Capability.Notice!);
            Assert.Equal(clips, test.offers.Voice.Enabled);
            Assert.Equal(clips, test.offers.Audio.Enabled);
            if (clips) await test.SaveScriptAsync(test.Narrate().Prompt);
            return test;
        }

        private Guid? revision;
        public async Task SaveScriptAsync(string text)
        {
            var content = new { kit = "artifact-v1", recipe = "static-v1", files = new[] { new { path = "voice.txt", text } } };
            using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/workspaces/{api.WorkspaceId}/works/{work}/draft")
            {
                Content = JsonContent.Create(new { content, revision, files = Array.Empty<string>() })
            };
            request.Headers.Add("If-Ayrport-Release-Revision", "1");
            using var response = await Client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            revision = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetGuid();
        }

        public MediaRequest Next() => new(Guid.NewGuid(), offers.Capability.Notice!, true, "A shore", Rights: true);
        public MediaRequest Narrate() => new(Guid.NewGuid(), offers.Voice.Notice!, true, "The boat sailed home.",
            Operation: "voice", Rights: true, Voice: "voice-1", Language: "en-US", Pace: 1.25);
        public MediaRequest Audio() => new(Guid.NewGuid(), offers.Audio.Notice!, true, "Soft waves on a beach",
            Operation: "audio", Rights: true);
        public Task<HttpResponseMessage> SendAsync(MediaRequest request) => Client.PostAsJsonAsync(Url, request);

        public async Task<Guid> QueueAsync(MediaRequest request)
        {
            using var response = await SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<JobStatus>())!.Id;
        }

        public async Task<string> StateAsync(Guid id) =>
            (await Client.GetFromJsonAsync<JobStatus>($"{Url}/{id}"))!.State;
        private long version;
        /// <summary>What the jobs keep: the title's version isn't counted.</summary>
        public async Task<long> BytesAsync() =>
            await api.DbAsync(db => RetainedStorage.UsedBytesAsync(db, api.WorkspaceId, default)) - version;
        public Task ExpireLeaseAsync(Guid id) => api.DbAsync(db => db.Set<MediaJob>().Where(j => j.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.LeaseUntil, DateTimeOffset.UtcNow.AddMinutes(-1))));

        public async Task RunAsync()
        {
            await using var scope = Host.Services.CreateAsyncScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<MediaJobRunner>().ProcessNextAsync(default));
        }

        public Task<MediaReceipt> SendAsync(MediaOrder order, CancellationToken ct)
        {
            Orders.Add(order);
            return Answer(order);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Host.DisposeAsync();
            await Server.DisposeAsync();
        }
    }
}
