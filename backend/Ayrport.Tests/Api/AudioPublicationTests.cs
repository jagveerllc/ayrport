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

            // A part of what is stored plays as a track of its own.
            await File.WriteAllBytesAsync(input, Tone(20));
            File.Delete(output);
            await AudioProcessor.ProcessAsync("wav", input, output, default);
            var song = (await AudioArtifact.ReadAsync(output, default)).Mp3;
            byte[]? Part(int start, int duration)
            {
                var (offset, count) = AudioArtifact.CutRange(song.Length, start, duration);
                return AudioArtifact.Cut(song.AsSpan((int)offset, count), duration);
            }
            Assert.Null(Part(16, 5));
            foreach (var (start, duration) in new[] { (0, 5), (7, 10), (15, 5) })
            {
                var part = Part(start, duration)!;
                Assert.InRange(part.Length, duration * 16000 - 418, duration * 16000 + 418);
                Assert.InRange(song.AsSpan().IndexOf(part), start * 16000 - 1254, start * 16000 + 418);
                await File.WriteAllBytesAsync(input, part);
                File.Delete(output);
                await AudioProcessor.ProcessAsync("mp3", input, output, default);
                Assert.InRange((await AudioArtifact.ReadAsync(output, default)).DurationSeconds, duration, duration + 1);
            }
            File.Delete(output);
            await File.WriteAllBytesAsync(input, encoded.Mp3);
            await AudioProcessor.ProcessAsync("mp3", input, output, default);
            await File.WriteAllBytesAsync(output, (await File.ReadAllBytesAsync(output))[..^1]);
            await Assert.ThrowsAsync<InvalidDataException>(() => AudioArtifact.ReadAsync(output, default));
            File.Delete(output);
            await File.WriteAllTextAsync(input, "not audio");
            await Assert.ThrowsAsync<InvalidDataException>(() => AudioProcessor.ProcessAsync("wav", input, output, default));
        }
        finally { dir.Delete(recursive: true); }
    }
}
