using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Delivery;
using Ayrport.Api.Endpoints;
using Ayrport.Api.Storage;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;
using Ayrport.Infrastructure.Works;
using Ayrport.Processor;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

public sealed class AudioPublicationTests
{
    public sealed class AudioFactAttribute : FactAttribute
    {
        public AudioFactAttribute(bool database = false)
        {
            if (!File.Exists("/usr/bin/ffmpeg") && !File.Exists("/usr/local/bin/ffmpeg"))
                Skip = "Install FFmpeg with libmp3lame to exercise the isolated audio processor.";
            else if (database && !PostgresFactAttribute.IsConfigured) Skip = PostgresFactAttribute.SkipReason;
        }
    }

    [Theory]
    [InlineData("bytes=0-0", 0, 0)]
    [InlineData("bytes=25-", 25, 99)]
    [InlineData("bytes=15-500", 15, 99)]
    [InlineData("bytes=-5", 95, 99)]
    [InlineData("bytes=-101", 0, 99)]
    public void Single_ranges_are_bounded(string request, long start, long end) =>
        Assert.Equal((start, end), ByteRange.Parse(request, 100));

    [Theory]
    [InlineData("bytes=100-")]
    [InlineData("bytes=12-9")]
    [InlineData("bytes=-0")]
    [InlineData("bytes=2-3,7-8")]
    [InlineData("frames=0-10")]
    [InlineData("bytes=18446744073709551616-")]
    public void Invalid_ranges_fail_closed(string request) =>
        Assert.Null(ByteRange.Parse(request, 100));

    internal static byte[] Tone(int seconds = 1)
    {
        using var stream = new MemoryStream();
        using var wav = new BinaryWriter(stream);
        wav.Write("RIFF"u8);
        wav.Write(36 + 16000 * seconds);
        wav.Write("WAVEfmt "u8);
        wav.Write(16);
        wav.Write((short)1);
        wav.Write((short)1);
        wav.Write(8000);
        wav.Write(16000);
        wav.Write((short)2);
        wav.Write((short)16);
        wav.Write("data"u8);
        wav.Write(16000 * seconds);
        for (var i = 0; i < 8000 * seconds; i++) wav.Write((short)(10000 * Math.Sin(i * 0.2)));
        return stream.ToArray();
    }

    [AudioFact]
    public async Task Encoder_accepts_wav_and_mp3_but_rejects_truncated_frames_and_malformed_sources()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var input = Path.Combine(dir.FullName, "source");
            var output = Path.Combine(dir.FullName, "processed");
            await File.WriteAllBytesAsync(input, Tone());
            await AudioProcessor.ProcessAsync("wav", input, output, default);
            var result = await AudioArtifact.ReadAsync(output, default);
            Assert.Equal(1, result.DurationSeconds);
            Assert.Equal(AudioArtifact.Peaks, result.Waveform.Length);
            Assert.True(result.Waveform.Max() > 20);
            Assert.Null(result.Clip);
            await Assert.ThrowsAsync<InvalidDataException>(() => AudioProcessor.ProcessAsync("wav", input,
                Path.Combine(dir.FullName, "overlong"), default, 0, 5));
            await File.WriteAllBytesAsync(input, result.Mp3);
            File.Delete(output);
            await AudioProcessor.ProcessAsync("mp3", input, output, default);
            var encoded = await AudioArtifact.ReadAsync(output, default);
            Assert.Equal(255, encoded.Mp3[0]);
            await File.WriteAllBytesAsync(output, (await File.ReadAllBytesAsync(output))[..^1]);
            await Assert.ThrowsAsync<InvalidDataException>(() => AudioArtifact.ReadAsync(output, default));
            File.Delete(output);
            await File.WriteAllTextAsync(input, "not audio");
            await Assert.ThrowsAsync<InvalidDataException>(() => AudioProcessor.ProcessAsync("wav", input, output, default));
        }
        finally { dir.Delete(recursive: true); }
    }

    [AudioFact(database: true)]
    public async Task Track_upload_preview_range_metering_and_withdrawal()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            await using var people = await TeamPeople.CreateAsync((connection, subject, claims) =>
                new AyrportApiFactory(new()
                {
                    ["ConnectionStrings:Database"] = connection, ["Storage:Mode"] = "local",
                    ["Storage:Root"] = dir.FullName, ["Processing:Mode"] = "local",
                    ["Processing:ProcessorPath"] = Path.Combine(AppContext.BaseDirectory, "Ayrport.Processor.dll"),
                    ["GameDelivery:Enabled"] = "false", ["Catalog:EnabledKinds:0"] = "track"
                }, configure: builder => builder.UseTestSubject(subject, claims)));
            var host = people.Host("editor");
            using var editor = host.CreateClient();
            var visitor = people.Host(null!);
            using var guest = visitor.CreateClient();
            var workspace = people.Accounts.Team("records", "editor");
            await using var db = people.Db();
            people.Accounts.Publish(workspace);
            var path = $"/api/workspaces/{workspace}/games";
            var draft = new { title = "Song", description = "A track", slug = "song", kind = "track" };
            using var created = await editor.PostAsJsonAsync(path, draft);
            Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
            var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var studio = $"{path}/{id}";
            using var upload = new ByteArrayContent(Tone(7));
            upload.Headers.ContentType = new("audio/wav");
            using var invalid = await editor.PostAsync(studio + "/audio?clipDurationSeconds=60", upload);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var job = await editor.PostAsync(studio + "/audio?clipStartSeconds=1&clipDurationSeconds=5", upload);
            Assert.True(job.StatusCode == HttpStatusCode.Accepted, await job.Content.ReadAsStringAsync());
            var jobData = await job.Content.ReadFromJsonAsync<JsonElement>();
            var audioId = jobData.GetProperty("id").GetGuid();
            var clipAudioId = jobData.GetProperty("clipAudioId").GetGuid();
            using var processor = ActivatorUtilities.CreateInstance<AudioProcessing>(host.Services);
            await processor.ProcessAsync(audioId, default);
            var audio = await db.AudioAssets.AsNoTracking().SingleAsync(a => a.Id == audioId);
            Assert.Equal("Ready", audio.Status);
            Assert.InRange(audio.ClipBytes, 80000, 81500);
            Assert.Equal(audio.Bytes + audio.ClipBytes, await RetainedStorage.UsedBytesAsync(db, workspace, default));
            var editions = new EditionStore(db);
            Assert.Null(await editions.ClipAsync(id, audioId, Guid.NewGuid()));
            Assert.Equal((1, 5), await editions.ClipAsync(id, audioId, clipAudioId));
            async Task<string> Token() => (await editor.GetFromJsonAsync<JsonElement>(studio)).GetProperty("stateToken").GetString()!;
            using var edition = await editor.PostAsJsonAsync(studio + "/editions", new
                { language = "en", author = "Alice", audioId, clipAudioId, stateToken = await Token() });
            Assert.True(edition.IsSuccessStatusCode, await edition.Content.ReadAsStringAsync());
            var release = (await edition.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("releaseId").GetGuid();
            var url = $"/api/works/{id}/audio/{audioId}?releaseId={release}";
            var clipUrl = $"/api/works/{id}/audio/{clipAudioId}?releaseId={release}";
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(clipUrl)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync(url + "&preview=true")).StatusCode);
            (await editor.PutAsJsonAsync(studio, new { draft.title, draft.description, audience = "Public",
                stateToken = await Token() })).EnsureSuccessStatusCode();
            var row = await db.Games.AsNoTracking().SingleAsync(g => g.Id == id);
            (await editor.PutAsJsonAsync(studio + "/publication", PublicationBody.For(row))).EnsureSuccessStatusCode();
            Task<long> Meter() => visitor.Services.SentAsync(db, workspace);
            var initial = await Meter();
            Assert.Equal(audio.ClipBytes, (await guest.GetByteArrayAsync(clipUrl)).LongLength);
            var before = await Meter();
            Assert.Equal(initial + audio.ClipBytes, before);
            using var head = await guest.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
            Assert.Equal(audio.Bytes, head.Content.Headers.ContentLength);
            Assert.Equal("same-origin", Assert.Single(head.Headers.GetValues("Cross-Origin-Resource-Policy")));
            Assert.Equal(before, await Meter());
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new(5, 104);
            using var range = await guest.SendAsync(request);
            Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
            Assert.True(range.Headers.CacheControl?.NoStore);
            Assert.Equal($"bytes 5-104/{audio.Bytes}", range.Content.Headers.ContentRange?.ToString());
            Assert.Equal(100, (await range.Content.ReadAsByteArrayAsync()).Length);
            Assert.Equal(before + 100, await Meter());
            // Where it is for sale, everyone hears the sample. The recording takes the purchase.
            await using (var shop = new AyrportApiFactory(new()
            {
                ["ConnectionStrings:Database"] = people.ConnectionString, ["Storage:Mode"] = "local",
                ["Storage:Root"] = dir.FullName, ["GameDelivery:Enabled"] = "false", ["Catalog:EnabledKinds:0"] = "track",
                [$"Commerce:Resources:{id}"] = "song"
            }) { Accounts = people.Accounts })
            {
                using var passerby = shop.CreateClient();
                var locked = await passerby.GetFromJsonAsync<JsonElement>($"/api/works/{id}");
                Assert.Equal(JsonValueKind.Null, locked.GetProperty("audioUrl").ValueKind);
                Assert.DoesNotContain(audioId.ToString(), locked.GetRawText());
                Assert.Equal(audio.DurationSeconds, locked.GetProperty("edition").GetProperty("durationSeconds").GetInt32());
                Assert.Equal(audio.ClipBytes, (await passerby.GetByteArrayAsync(locked.GetProperty("clipUrl").GetString())).LongLength);
                Assert.Equal(HttpStatusCode.NotFound, (await passerby.GetAsync(url)).StatusCode);
            }
            before = await Meter() - 100;
            using var bad = new HttpRequestMessage(HttpMethod.Get, url);
            bad.Headers.Range = new(audio.Bytes, null);
            Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, (await guest.SendAsync(bad)).StatusCode);
            Assert.Equal(before + 100, await Meter());
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(url.Replace(release.ToString(), Guid.NewGuid().ToString()))).StatusCode);
            people.Accounts.Publish(workspace, limits: new() { ["monthly_delivery_mb"] = 0 });
            Assert.Equal(HttpStatusCode.TooManyRequests, (await guest.GetAsync(clipUrl)).StatusCode);
            Assert.Equal(before + 100, await Meter());
            people.Accounts.Publishing(workspace, _ => new(workspace, true, TestAccounts.LongPaid, Suspended: true));
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(url)).StatusCode);
            people.Accounts.Publish(workspace);
            Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(clipUrl)).StatusCode);
            (await editor.PutAsJsonAsync(studio + "/publication", new { published = false })).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(clipUrl)).StatusCode);
            await processor.SweepAsync(db, DateTimeOffset.UtcNow.AddDays(2), default);
            Assert.True(await db.AudioAssets.AnyAsync(a => a.Id == audioId));
            await db.GameReleases.Where(r => r.Id == release).ExecuteUpdateAsync(q => q.SetProperty(r => r.IsValidated, false));
            await processor.SweepAsync(db, DateTimeOffset.UtcNow.AddDays(2), default);
            Assert.False(await db.AudioAssets.AnyAsync(a => a.Id == audioId));
            var storage = host.Services.GetRequiredService<AudioStorage>();
            Assert.False(File.Exists(storage.FilePath(audioId, "stream.mp3")));
            Assert.False(File.Exists(storage.FilePath(clipAudioId, "stream.mp3")));
        }
        finally { dir.Delete(recursive: true); }
    }
}
