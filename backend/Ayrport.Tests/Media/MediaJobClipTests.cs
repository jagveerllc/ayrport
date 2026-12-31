using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Api.MediaJobs;
using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Api;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using static Ayrport.Tests.Media.GameMediaApi;

namespace Ayrport.Tests.Media;

public sealed partial class MediaJobTests
{
    private static byte[] Clip(int seconds = 1)
    {
        using var stream = new MemoryStream();
        using var wav = new BinaryWriter(stream);
        wav.Write("RIFF"u8);
        wav.Write(36 + 32000 * seconds);
        wav.Write("WAVEfmt "u8);
        wav.Write(16);
        wav.Write((short)1);
        wav.Write((short)1);
        wav.Write(16000);
        wav.Write(32000);
        wav.Write((short)2);
        wav.Write((short)16);
        wav.Write("data"u8);
        wav.Write(32000 * seconds);
        for (var i = 0; i < 16000 * seconds; i++) wav.Write((short)(10000 * Math.Sin(i * 0.2)));
        return stream.ToArray();
    }

    [Fact]
    public void Clip_inspection_requires_canonical_bounded_PCM_frames()
    {
        var wav = Clip();
        Assert.True(JobAudio.Valid(wav));
        Assert.True(JobAudio.Valid(Clip(90)));
        Assert.False(JobAudio.Valid(Clip(91)));
        Assert.False(JobAudio.Valid(wav[..43]));
        Assert.False(JobAudio.Valid([.. wav, 0]));
        Assert.False(JobAudio.Valid(TestImages.Png(320, 180)));
        foreach (var field in new[] { 0, 4, 8, 12, 16, 20, 22, 24, 28, 32, 34, 36, 40 })
        {
            var bad = wav.ToArray();
            bad[field] ^= 1;
            Assert.False(JobAudio.Valid(bad));
        }
    }

    [Fact]
    public void Clip_offers_require_artifact_budget_and_bind_the_approved_catalog()
    {
        var limit = new MediaLimit { Requests = 1, Concurrent = 1, CostMicros = 100 };
        MediaJobOptions Settings(string id, bool audio = false) => new()
        {
            Enabled = true, ApiKey = "private", Endpoint = "https://gateway.example.test/",
            Installation = limit, Workspace = limit, Person = limit,
            Voice = new()
            {
                Enabled = true, Model = "synth", Disclosure = "Test", MaxCostMicros = 80,
                Voices = [id], Languages = ["en-US"]
            },
            Audio = new() { Enabled = audio, Model = "licensed", Disclosure = "Test", MaxCostMicros = 50 }
        };
        var settings = Settings("voice-1");
        var budget = new ProviderBudget { InstallationMicros = 100, WorkspaceMicros = 100, PersonMicros = 100 };
        var project = settings.Offers(PublicationKinds.Game, budget);
        Assert.True(project.Voice.Enabled);
        Assert.False(project.Audio.Enabled);
        Assert.False(project.Capability.Enabled);
        Assert.NotEqual(project.Voice.Notice, Settings("voice-2").Offers(PublicationKinds.Game, budget).Voice.Notice);
        Assert.False(Settings("https://untrusted.example").Configured);
        var both = Settings("voice-1", audio: true);
        Assert.False(both.Offers("unknown", budget).Voice.Enabled);
        Assert.True(both.Offers(PublicationKinds.Game, budget).Audio.Enabled);
        Assert.False(both.Offers(PublicationKinds.Game, new()).Audio.Enabled);
    }

    [Fact]
    public async Task Voice_order_sends_only_one_paragraph_and_approved_settings_and_rejects_result_urls()
    {
        var order = new MediaOrder(Guid.NewGuid(), "voice", "licensed", 80, "The boat sailed home.",
            null, null, "voice-1", "en-US", 1.25);
        var handler = new Handler();
        using var client = new HttpClient(handler);
        var gateway = new MediaGateway(client, new() { Endpoint = "https://gateway.example.test/render", ApiKey = "private" });
        await Assert.ThrowsAsync<JsonException>(() => gateway.SendAsync(order, default));
        Assert.Equal(JsonSerializer.Serialize(new
        {
            order.Id, order.Operation, order.Model, order.MaxCostMicros, order.Prompt,
            order.Voice, order.Language, order.Pace
        }, JsonSerializerOptions.Web), handler.Json);
    }

    private static MediaReceipt Licensed(MediaOrder order) =>
        new(order.Id, order.Model, true, 25, Audio: Clip(), Licensed: true, Voice: order.Voice);

    [PostgresFact]
    public async Task Editor_pages_scope_jobs_before_the_limit_and_keep_live_work_ahead_of_history()
    {
        await using var api = await StartAsync();
        await using var test = await Scenario.OpenAsync(api, clips: true);
        test.Answer = order => Task.FromResult(Licensed(order));
        var accepted = await test.QueueAsync(test.Narrate());
        await test.RunAsync();
        (await test.Client.PostAsync($"{test.Url}/{accepted}/accept", null)).EnsureSuccessStatusCode();
        var ready = await test.QueueAsync(test.Narrate());
        await test.RunAsync();
        var reserved = await test.QueueAsync(test.Narrate());
        var now = DateTimeOffset.UtcNow;
        MediaJob History(string operation, string actor = Owner) => new()
        {
            Id = Guid.NewGuid(), GameId = test.Game, WorkspaceId = api.WorkspaceId, Subject = actor,
            Operation = operation, State = "failed", CreatedAt = now, ExpiresAt = now.AddHours(1),
            Model = "test", Notice = "old"
        };
        await api.DbAsync(async db =>
        {
            for (var i = 0; i < 50; i++) db.Add(History("voice"));
            db.AddRange(History("voice", Stranger), History("edit"), History("image"), History("audio"));
            await db.SaveChangesAsync();
        });

        async Task<JobPage> Page(string scope, int page = 1) =>
            (await test.Client.GetFromJsonAsync<JobPage>($"{test.Url}?scope={scope}&page={page}"))!;
        var first = await Page("voice");
        Assert.True(first.HasMore);
        Assert.Equal(50, first.Jobs.Length);
        Assert.Equal(new[] { reserved, ready, accepted }, first.Jobs.Take(3).Select(j => j.Id));
        var second = await Page("voice", 2);
        Assert.False(second.HasMore);
        var voices = first.Jobs.Concat(second.Jobs).ToArray();
        Assert.Equal(53, voices.Length);
        Assert.Equal(53, voices.DistinctBy(j => j.Id).Count());
        Assert.All(voices, j => Assert.Equal("voice", j.Operation));
        Assert.Equal("audio", Assert.Single((await Page("audio")).Jobs).Operation);
        Assert.Equal(new[] { "edit", "image" }, (await Page("image")).Jobs.Select(j => j.Operation).Order());
        Assert.Equal(HttpStatusCode.BadRequest, (await test.Client.GetAsync(test.Url + "?scope=invalid")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await test.Client.GetAsync(test.Url + "?page=0")).StatusCode);
    }

    [PostgresFact]
    public async Task Narration_tracks_a_saved_line_at_reservation_dispatch_review_and_acceptance()
    {
        await using var api = await StartAsync();
        await using var test = await Scenario.OpenAsync(api, clips: true);
        var request = test.Narrate();
        Assert.Equal(HttpStatusCode.BadRequest, (await test.SendAsync(request with { Prompt = "Not in the script." })).StatusCode);
        var stale = await test.QueueAsync(request);
        await test.SaveScriptAsync("Replacement");
        await test.RunAsync();
        Assert.Empty(test.Orders);
        Assert.Equal("failed", await test.StateAsync(stale));
        await test.SaveScriptAsync("Opening line.\r\n" + request.Prompt);
        test.Answer = order => Task.FromResult(Licensed(order));
        var ready = await test.QueueAsync(test.Narrate());
        await test.RunAsync();
        Assert.Equal("ready", await test.StateAsync(ready));
        await test.SaveScriptAsync("Removed");
        Assert.Equal(HttpStatusCode.NotFound, (await test.Client.GetAsync($"{test.Url}/{ready}/result")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await test.Client.PostAsync($"{test.Url}/{ready}/accept", null)).StatusCode);
    }

    [PostgresFact]
    public async Task Narration_requires_approved_voice_language_pace_and_rights_then_retains_the_private_receipt()
    {
        await using var api = await StartAsync();
        await using var test = await Scenario.OpenAsync(api, clips: true);
        var input = test.Narrate();
        foreach (var bad in new[]
        {
            input with { Voice = "unknown" }, input with { Language = "unapproved" }, input with { Pace = 2.01 },
            input with { Voice = null }, input with { Rights = false }, input with { Approved = false },
            input with { Prompt = "First.\nSecond." }, input with { Prompt = "Clone a famous voice." },
            input with { Image = Clip() }, test.Audio() with { Voice = "voice-1" },
            test.Audio() with { Prompt = "Reproduce a copyrighted song." },
            test.Audio() with { Prompt = "Create a famous singer's voice." }
        }) Assert.Equal(HttpStatusCode.BadRequest, (await test.SendAsync(bad)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await test.SendAsync(input with { Notice = test.Audio().Notice })).StatusCode);
        Assert.False(await api.DbAsync(db => db.Set<MediaCharge>().AnyAsync()));
        var stale = await test.QueueAsync(test.Narrate());
        await api.DbAsync(db => db.Set<MediaJob>().Where(j => j.Id == stale)
            .ExecuteUpdateAsync(set => set.SetProperty(j => j.Voice, "unapproved")));
        await test.RunAsync();
        Assert.Empty(test.Orders);
        Assert.Equal("failed", await test.StateAsync(stale));
        var id = await test.QueueAsync(input);
        test.Answer = order => Task.FromResult(Licensed(order));
        await test.RunAsync();
        var sent = Assert.Single(test.Orders);
        Assert.Equal(new MediaOrder(id, "voice", "studio-Voice", 80, input.Prompt, null, null,
            input.Voice, input.Language, input.Pace), sent);
        Assert.Equal("ready", await test.StateAsync(id));
        using var preview = await test.Client.GetAsync($"{test.Url}/{id}/result");
        Assert.Equal("audio/wav", preview.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Clip(), await preview.Content.ReadAsByteArrayAsync());
        using var accepted = await test.Client.PostAsync($"{test.Url}/{id}/accept", null);
        accepted.EnsureSuccessStatusCode();
        var receipt = await accepted.Content.ReadFromJsonAsync<JobStatus>();
        Assert.True(receipt is { State: "accepted", Voice: "voice-1", Language: "en-US", Pace: 1.25,
            RightsApprovedAt: not null, AcceptedAt: not null });
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Clip())), receipt!.CandidateSha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input.Prompt))),
            receipt.TranscriptSha256);
        await api.DbAsync(db => MediaJob.SweepAsync(db, DateTimeOffset.UtcNow.AddHours(25), default));
        var row = await api.DbAsync(db => db.Set<MediaJob>().SingleAsync(j => j.Id == id));
        Assert.Null(row.Prompt);
        Assert.Null(row.Candidate);
        Assert.Equal(receipt.CandidateSha256, row.CandidateSha256);
        Assert.Equal(input.Notice, row.Notice);
        Assert.NotNull(row.AcceptedAt);
    }

    [PostgresFact]
    public async Task Unlicensed_wrong_voice_or_malformed_recordings_never_preview_and_a_canceled_clip_cannot_rebill()
    {
        await using var api = await StartAsync();
        await using var test = await Scenario.OpenAsync(api, clips: true);
        foreach (var change in new Func<MediaReceipt, MediaReceipt>[]
        {
            r => r with { Licensed = false }, r => r with { Voice = "other" }, r => r with { Safe = false },
            r => r with { Audio = TestImages.Png(320, 180) }, r => r with { Image = Clip() }
        })
        {
            var id = await test.QueueAsync(test.Narrate());
            test.Answer = order => Task.FromResult(change(Licensed(order)));
            await test.RunAsync();
            Assert.Equal("failed", await test.StateAsync(id));
            Assert.Equal(HttpStatusCode.NotFound, (await test.Client.GetAsync($"{test.Url}/{id}/result")).StatusCode);
        }
        var input = test.Audio();
        var before = await test.BytesAsync();
        var canceled = await test.QueueAsync(input);
        test.Answer = async order =>
        {
            (await test.Client.PostAsync($"{test.Url}/{order.Id}/cancel", null)).EnsureSuccessStatusCode();
            return Licensed(order);
        };
        await test.RunAsync();
        Assert.Equal("canceled", await test.StateAsync(canceled));
        Assert.Equal(before, await test.BytesAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await test.Client.PostAsync($"{test.Url}/{canceled}/accept", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await test.SendAsync(input)).StatusCode);
        Assert.Single(test.Orders, o => o.Id == canceled && o.MaxCostMicros == 50);
        var charge = await api.DbAsync(db => db.Set<MediaCharge>().SingleAsync(c => c.Id == canceled));
        Assert.False(charge.Unconfirmed);
        Assert.Equal(25, charge.CostMicros);
    }
}
