using Ayrport.Application.Media;

namespace Ayrport.Api.Storage;

/// <summary>Object names for work media. Sources and processor outputs are transient; renditions are served.</summary>
public static class WorkMediaKeys
{
    public static string Source(Guid mediaId) => $"media/{mediaId:N}/source";
    public static string Output(Guid mediaId) => $"media/{mediaId:N}/output.tar";

    public static string Rendition(Guid mediaId, string rendition, bool svg = false) => MediaRenditions.IsName(rendition)
        ? $"media/{mediaId:N}/{ProcessedMediaVerifier.FileName(rendition, svg)}"
        : throw new ArgumentException("Unknown rendition.", nameof(rendition));

    public static readonly string[] RenditionNames = [.. MediaRenditions.Gallery.Select(spec => spec.Name)];
}

/// <summary>
/// Local storage (Development only, like the rest of local storage): sources under <c>media-sources/</c>, the
/// processor's output under <c>media-staging/</c>, verified renditions under <c>media/</c>.
/// </summary>
public sealed class LocalWorkMediaStorage(StoragePaths paths, bool canUpload) : IWorkMediaStorage
{
    public bool CanUpload => canUpload;
    public bool CanRead => true;

    public string SourcePath(Guid mediaId) => Path.Combine(paths.Root, "media-sources", mediaId.ToString("N"));
    public string StagingPath(Guid mediaId) => Path.Combine(paths.Root, "media-staging", mediaId.ToString("N"));
    public string RenditionDirectory(Guid mediaId) => Path.Combine(paths.Root, "media", mediaId.ToString("N"));

    public string RenditionPath(Guid mediaId, string rendition, bool svg = false) => MediaRenditions.IsName(rendition)
        ? Path.Combine(RenditionDirectory(mediaId), ProcessedMediaVerifier.FileName(rendition, svg))
        : throw new ArgumentException("Unknown rendition.", nameof(rendition));

    public async Task SaveSourceAsync(Guid mediaId, ReadOnlyMemory<byte> content, CancellationToken ct = default)
    {
        var path = SourcePath(mediaId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            64 * 1024, FileOptions.Asynchronous);
        await file.WriteAsync(content, ct);
    }

    public async Task CopyRenditionAsync(Guid mediaId, string rendition, Stream destination,
        CancellationToken ct = default, bool svg = false)
    {
        await using var file = new FileStream(RenditionPath(mediaId, rendition, svg), FileMode.Open, FileAccess.Read,
            FileShare.Read, 64 * 1024, FileOptions.Asynchronous);
        await file.CopyToAsync(destination, ct);
    }

    public Task DeleteAsync(Guid mediaId, CancellationToken ct = default)
    {
        // File.Delete accepts a missing file but not a missing directory (no upload has made media-sources/ yet).
        if (File.Exists(SourcePath(mediaId)))
            File.Delete(SourcePath(mediaId));
        foreach (var directory in new[] { StagingPath(mediaId), RenditionDirectory(mediaId) })
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        return Task.CompletedTask;
    }
}

/// <summary>
/// GCS: sources and processor outputs in the private upload bucket, renditions in the private release bucket. Both
/// are read only by trusted code; players get the bytes through the API, never a bucket URL.
/// </summary>
public sealed class GcsWorkMediaStorage(GcsWorkStorage storage, bool canUpload) : IWorkMediaStorage
{
    public bool CanUpload => canUpload;
    public bool CanRead => true;

    public async Task SaveSourceAsync(Guid mediaId, ReadOnlyMemory<byte> content, CancellationToken ct = default)
    {
        using var stream = new MemoryStream(content.ToArray(), writable: false);
        await storage.UploadAsync(storage.UploadBucket, WorkMediaKeys.Source(mediaId), stream,
            "application/octet-stream", ct);
    }

    public Task CopyRenditionAsync(Guid mediaId, string rendition, Stream destination,
        CancellationToken ct = default, bool svg = false) =>
        storage.DownloadAsync(storage.ReleaseBucket, WorkMediaKeys.Rendition(mediaId, rendition, svg), destination, ct);

    public async Task DeleteAsync(Guid mediaId, CancellationToken ct = default)
    {
        await storage.DeleteAsync(storage.UploadBucket, WorkMediaKeys.Source(mediaId), ct);
        await storage.DeleteAsync(storage.UploadBucket, WorkMediaKeys.Output(mediaId), ct);
        await storage.DeleteAsync(storage.ReleaseBucket, WorkMediaKeys.Rendition(mediaId, "full", svg: true), ct);
        foreach (var rendition in WorkMediaKeys.RenditionNames)
            await storage.DeleteAsync(storage.ReleaseBucket, WorkMediaKeys.Rendition(mediaId, rendition), ct);
    }
}

/// <summary>No usable storage (<c>Storage:Mode=disabled</c>, or local storage outside Development).</summary>
public sealed class DisabledWorkMediaStorage : IWorkMediaStorage
{
    public bool CanUpload => false;
    public bool CanRead => false;

    public Task SaveSourceAsync(Guid mediaId, ReadOnlyMemory<byte> content, CancellationToken ct = default) =>
        throw new InvalidOperationException("The storage of pictures is disabled.");

    public Task CopyRenditionAsync(Guid mediaId, string rendition, Stream destination,
        CancellationToken ct = default, bool svg = false) =>
        throw new InvalidOperationException("The storage of pictures is disabled.");

    public Task DeleteAsync(Guid mediaId, CancellationToken ct = default) =>
        throw new InvalidOperationException("The storage of pictures is disabled.");
}
