using System.Net;
using System.Net.Http.Headers;
using Ayrport.Application.Publishing;
using Ayrport.Format;

namespace Ayrport.Processor;

/// <summary>
/// Processes one <c>.ayr</c> file with one-object GCS capabilities. This runs in the isolated Job: no workload identity,
/// Kubernetes token, service credential, or database access. What it stores is <see cref="WorkPackageProcessor"/>'s TAR.
/// </summary>
public static class RemotePackageProcessor
{
    public static async Task ProcessAsync(string sourceUrl, string outputUrl, CancellationToken ct,
        HttpMessageHandler? transport = null)
    {
        var source = RequireGcsSignedUrl(sourceUrl);
        var output = RequireGcsSignedUrl(outputUrl);
        using var client = new HttpClient(transport ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false
        }) { Timeout = Timeout.InfiniteTimeSpan };
        var scratch = Path.Combine(Path.GetTempPath(), "ayrport-process-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            await using var file = Create(Path.Combine(scratch, "work.ayr"));
            await using var tar = Create(Path.Combine(scratch, "work.tar"));
            if (await DownloadAsync(client, source, file, ct))
                await WorkPackageProcessor.ProcessAsync(file, tar, scratch, ct);
            else
                await WorkPackageProcessor.RejectAsync(new(PackageRejections.TooLarge), tar, ct);

            tar.Position = 0;
            using var content = new StreamContent(tar);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-tar");
            using var put = new HttpRequestMessage(HttpMethod.Put, output) { Content = content };
            using var result = await client.SendAsync(put, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!result.IsSuccessStatusCode)
                throw new IOException("The checked files could not be stored.");
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    /// <summary>False when it is larger than any file that is opened.</summary>
    private static async Task<bool> DownloadAsync(HttpClient client, Uri source, Stream file, CancellationToken ct)
    {
        var limit = new AyrLimits().File;
        using var get = new HttpRequestMessage(HttpMethod.Get, source);
        using var response = await client.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new InvalidDataException("The source object is unavailable.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[64 * 1024];
        for (int read; (read = await stream.ReadAsync(buffer, ct)) > 0;)
        {
            if (file.Length + read > limit) return false;
            await file.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return true;
    }

    private static FileStream Create(string path) =>
        new(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.Asynchronous);

    internal static Uri RequireGcsSignedUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.Host != "storage.googleapis.com" ||
            uri.Port != 443 || uri.UserInfo.Length != 0 ||
            !uri.Query.Contains("X-Goog-Signature=", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A signed Google Cloud Storage URL is required.");
        return uri;
    }
}
