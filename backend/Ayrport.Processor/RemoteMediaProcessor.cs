using System.Formats.Tar;
using System.Net;
using Ayrport.Application.Media;
using Ayrport.Domain.Media;

namespace Ayrport.Processor;

/// <summary>
/// Processes one game image with one-object GCS capabilities, in the isolated Job: no workload identity, Kubernetes
/// token, service credential or database access. The output is a flat TAR of what
/// <see cref="MediaProcessor"/> wrote: the renditions and their inventory, or a rejection.
/// </summary>
public static class RemoteMediaProcessor
{
    public static async Task ProcessAsync(MediaProfile profile, string sourceUrl, string outputUrl,
        CancellationToken ct, HttpMessageHandler? transport = null)
    {
        var source = RemotePackageProcessor.RequireGcsSignedUrl(sourceUrl);
        var output = RemotePackageProcessor.RequireGcsSignedUrl(outputUrl);
        using var client = new HttpClient(transport ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false
        }) { Timeout = Timeout.InfiniteTimeSpan };
        var scratch = Path.Combine(Path.GetTempPath(), "ayrport-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var image = Path.Combine(scratch, "source");
            var processed = Path.Combine(scratch, "output");
            var tar = Path.Combine(scratch, "output.tar");
            using (var get = new HttpRequestMessage(HttpMethod.Get, source))
            using (var response = await client.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new InvalidDataException("The source object is unavailable.");
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                await using var target = new FileStream(image, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 64 * 1024, FileOptions.Asynchronous);
                var buffer = new byte[64 * 1024];
                long total = 0;
                while (true)
                {
                    var remaining = GameMediaLimits.MaxBytes + 1 - total;
                    if (remaining <= 0) break;
                    var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), ct);
                    if (read == 0) break;
                    total += read;
                    // One byte over the limit is enough for the processor to refuse it as too large.
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }

            await MediaProcessor.ProcessAsync(image, processed, profile, ct);
            await using (var file = new FileStream(tar, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 64 * 1024, FileOptions.Asynchronous))
            {
                await using var writer = new TarWriter(file, leaveOpen: true);
                foreach (var path in Directory.EnumerateFiles(processed).Order(StringComparer.Ordinal))
                    await writer.WriteEntryAsync(path, Path.GetFileName(path), ct);
            }

            await using var artifact = new FileStream(tar, FileMode.Open, FileAccess.Read,
                FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
            using var content = new StreamContent(artifact);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-tar");
            using var put = new HttpRequestMessage(HttpMethod.Put, output) { Content = content };
            using var result = await client.SendAsync(put, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!result.IsSuccessStatusCode)
                throw new IOException("The media output could not be stored.");
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }
}
