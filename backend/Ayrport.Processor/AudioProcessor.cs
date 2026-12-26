using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using Ayrport.Application.Media;

namespace Ayrport.Processor;

/// <summary>Runs only inside the isolated processor. Decode a single audio stream to bounded,
/// 44.1 kHz stereo PCM. Encoding from those samples discards all original tags, artwork and paths.</summary>
public static class AudioProcessor
{
    public static async Task ProcessAsync(string format, string input, string output, CancellationToken ct,
        int? clipStartSeconds = null, int? clipDurationSeconds = null)
    {
        if (format is not ("wav" or "mp3") || new FileInfo(input).Length is <= 0 or > AudioArtifact.MaxInputBytes)
            throw new InvalidDataException("Expected PCM WAV or MP3.");
        var dir = Directory.CreateTempSubdirectory("ayrport-track-");
        try
        {
            var pcm = Path.Combine(dir.FullName, "decoded.pcm");
            var mp3 = Path.Combine(dir.FullName, "stream.mp3");
            var allowed = format == "mp3" ? "mp3,mp3float" : "pcm_u8,pcm_s16le,pcm_s24le,pcm_s32le,pcm_f32le";
            await RunAsync(["-xerror", "-protocol_whitelist", "file", "-f", format, "-codec_whitelist", allowed,
                "-i", Path.GetFullPath(input), "-map", "0:a:0", "-vn", "-sn", "-dn", "-t", (AudioArtifact.MaxSeconds + 1).ToString(),
                "-ac", "2", "-ar", "44100", "-f", "s16le", pcm], ct);
            var length = new FileInfo(pcm).Length;
            if (length is < 17640 or > AudioArtifact.MaxSeconds * 176400 || length % 4 != 0)
                throw new InvalidDataException("Only tracks between 100 milliseconds and 15 minutes are supported.");
            var header = new byte[AudioArtifact.Peaks + 8];
            BinaryPrimitives.WriteInt32LittleEndian(header, (int)(length / 4));
            await using (var raw = File.OpenRead(pcm))
            {
                var buffer = new byte[64 * 1024];
                while (raw.Position < raw.Length)
                {
                    var offset = raw.Position;
                    var count = (int)Math.Min(length - offset, buffer.Length);
                    await raw.ReadExactlyAsync(buffer.AsMemory(0, count), ct);
                    for (var i = 0; i < count; i += 2)
                    {
                        var sample = Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(i, 2)));
                        var peak = 4 + (int)((offset + i) * AudioArtifact.Peaks / length);
                        header[peak] = (byte)Math.Max(header[peak], Math.Min(255, sample >> 7));
                    }
                }
            }
            Task EncodeAsync(string destination, params string[] selection) => RunAsync(
                ["-f", "s16le", "-ar", "44100", "-ac", "2", .. selection, "-i", pcm,
                "-map_metadata", "-1", "-codec:a", "libmp3lame", "-b:a", "128k", "-write_xing", "0",
                "-id3v2_version", "0", "-write_id3v1", "0", "-f", "mp3", destination], ct);
            // Encode only the selected samples as a fresh MP3 so its first frames never depend on the full track.
            string? clip = null;
            if (clipStartSeconds is { } start && clipDurationSeconds is { } duration)
            {
                if (!AudioArtifact.ValidClip(start, duration) || (start + duration) * 176400 > length)
                    throw new InvalidDataException("Clip out of bounds.");
                clip = Path.Combine(dir.FullName, "clip.mp3");
                await EncodeAsync(clip, "-ss", start.ToString(CultureInfo.InvariantCulture),
                    "-t", duration.ToString(CultureInfo.InvariantCulture));
            }
            await EncodeAsync(mp3);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(AudioArtifact.Peaks + 4), checked((int)new FileInfo(mp3).Length));
            await using var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
            await target.WriteAsync(header, ct);
            await using var encoded = File.OpenRead(mp3);
            await encoded.CopyToAsync(target, ct);
            if (clip is not null)
            {
                await using var excerpt = File.OpenRead(clip);
                await excerpt.CopyToAsync(target, ct);
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    private static async Task RunAsync(string[] args, CancellationToken ct)
    {
        var info = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, CreateNoWindow = true };
        info.Environment.Clear();
        info.Environment["PATH"] = "/usr/bin:/bin:/usr/local/bin";
        foreach (var arg in new[] { "-nostdin", "-loglevel", "quiet", "-max_alloc", "67108864",
            "-threads", "1", "-filter_threads", "1" }.Concat(args))
            info.ArgumentList.Add(arg);
        using var child = Process.Start(info) ?? throw new IOException("Could not start encoder.");
        try { await child.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            throw;
        }
        if (child.ExitCode != 0) throw new InvalidDataException("Audio processing failed.");
    }

    public static async Task RemoteAsync(string format, string source, string output, CancellationToken ct,
        int? clipStartSeconds = null, int? clipDurationSeconds = null)
    {
        var get = RemotePackageProcessor.RequireGcsSignedUrl(source);
        var put = RemotePackageProcessor.RequireGcsSignedUrl(output);
        using var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false
        }) { Timeout = Timeout.InfiniteTimeSpan };
        var dir = Directory.CreateTempSubdirectory("ayrport-input-");
        try
        {
            var file = Path.Combine(dir.FullName, "source");
            var result = Path.Combine(dir.FullName, "output");
            using (var response = await client.GetAsync(get, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (response.StatusCode != HttpStatusCode.OK) throw new IOException("Source unavailable.");
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                await using var target = File.Create(file);
                var buffer = new byte[65536];
                int count;
                while ((count = await input.ReadAsync(buffer, ct)) != 0)
                {
                    if (target.Length + count > AudioArtifact.MaxInputBytes)
                        throw new InvalidDataException("Input too large.");
                    await target.WriteAsync(buffer.AsMemory(0, count), ct);
                }
            }
            await ProcessAsync(format, file, result, ct, clipStartSeconds, clipDurationSeconds);
            await using var encoded = File.OpenRead(result);
            using var request = new HttpRequestMessage(HttpMethod.Put, put) { Content = new StreamContent(encoded) };
            using var uploaded = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            uploaded.EnsureSuccessStatusCode();
        }
        finally { dir.Delete(recursive: true); }
    }
}
