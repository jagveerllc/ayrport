using Ayrport.Api.Startup;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Storage;

/// <summary>
/// The validated files of a release, for the people who make it: their export, and what an assistant reads for them.
/// Whoever asks has checked the access first. Players get files from the work's own origin only.
/// </summary>
public sealed class ReleaseStorage(IOptions<StorageOptions> storage, IServiceProvider services, IHostEnvironment environment)
{
    private StoragePaths? Local => storage.Value.Mode == StorageMode.Local && environment.IsDevelopment()
        ? services.GetRequiredService<StoragePaths>() : null;

    /// <summary>Whether they can be read now. Of a bucket, only the download itself can tell.</summary>
    public bool CanRead(Guid releaseId, IEnumerable<string> paths) =>
        storage.Value.Mode == StorageMode.Gcs || Local is { } local && paths.All(path => File.Exists(LocalPath(local, releaseId, path)));

    public async Task CopyAsync(Guid releaseId, string path, Stream destination, CancellationToken ct)
    {
        if (Local is not { } local)
        {
            var bucket = services.GetRequiredService<IProcessingStorage>();
            await bucket.DownloadAsync(bucket.ReleaseBucket, GcsWorkStorage.ReleaseKey(releaseId, path), destination, ct);
            return;
        }
        await using var file = new FileStream(LocalPath(local, releaseId, path), FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous);
        await file.CopyToAsync(destination, ct);
    }

    /// <summary><paramref name="bytes"/> bytes of the file from <paramref name="start"/> on, as an answer's body.</summary>
    public async Task SendAsync(Guid releaseId, string path, HttpResponse response, long start, long bytes, CancellationToken ct)
    {
        if (Local is { } local)
            await response.SendFileAsync(LocalPath(local, releaseId, path), start, bytes, ct);
        else
        {
            var bucket = services.GetRequiredService<IProcessingStorage>();
            await bucket.DownloadAsync(bucket.ReleaseBucket, GcsWorkStorage.ReleaseKey(releaseId, path), response.Body, ct, start,
                start + bytes - 1);
        }
    }

    private static string LocalPath(StoragePaths paths, Guid releaseId, string path) =>
        Path.Combine(paths.Release(releaseId), path.Replace('/', Path.DirectorySeparatorChar));
}
