using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Options;
using Google;
using Google.Apis.Auth.OAuth2;
using Google.Cloud.Storage.V1;
using Microsoft.EntityFrameworkCore;
using Ayrport.Format;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.Storage;

/// <summary>
/// The object storage the processing worker moves packages, processor output and releases through: GCS in
/// production (<see cref="GcsWorkStorage"/>), an in-memory store in tests.
/// </summary>
public interface IProcessingStorage
{
    string UploadBucket { get; }
    string ReleaseBucket { get; }
    Task UploadAsync(string bucket, string key, Stream content, string contentType, CancellationToken ct);
    Task DownloadAsync(string bucket, string key, Stream destination, CancellationToken ct, long? start = null,
        long? end = null);
    /// <summary>Copies an object within its bucket, without its bytes coming here.</summary>
    Task CopyAsync(string bucket, string from, string to, CancellationToken ct);
    Task<string> SignReadAsync(string bucket, string key, TimeSpan ttl, CancellationToken ct);
    Task<string> SignWriteAsync(string bucket, string key, TimeSpan ttl, CancellationToken ct);
    Task DeleteAsync(string bucket, string key, CancellationToken ct);

    /// <summary>Everything that is stored of a release, or was copied for one that never came.</summary>
    Task DeleteReleaseAsync(Guid releaseId, CancellationToken ct);
}

/// <summary>Private object storage; raw bucket URLs are never sent to players.</summary>
public sealed class GcsWorkStorage(IOptions<StorageOptions> options) : IProcessingStorage, IDisposable
{
    /// <summary>Per upload in progress; a multiple of <see cref="UploadObjectOptions.MinimumChunkSize"/>.</summary>
    private const int StreamChunkBytes = 4 * UploadObjectOptions.MinimumChunkSize;

    private readonly SemaphoreSlim initialization = new(1, 1);
    private StorageClient? client;
    private UrlSigner? signer;

    public string UploadBucket => Required(options.Value.UploadBucket, "Storage:UploadBucket");
    public string ReleaseBucket => Required(options.Value.ReleaseBucket, "Storage:ReleaseBucket");

    public static string SourceKey(Guid uploadId) => $"uploads/{uploadId:N}/source.ayr";
    public static string PartKey(Guid id) => $"upload-parts/{id:N}/part";
    public static string OutputKey(Guid uploadId) => $"uploads/{uploadId:N}/validated.tar";
    public static string ReleaseKey(Guid releaseId, string path) => $"releases/{releaseId:N}/{path}";

    public async Task UploadAsync(string bucket, string key, Stream content,
        string contentType, CancellationToken ct)
    {
        var (storage, _) = await ClientsAsync(ct);
        // A stream of unknown length is sent chunk by chunk, each held in memory until the bucket has it.
        var options = content.CanSeek ? null : new UploadObjectOptions { ChunkSize = StreamChunkBytes };
        await storage.UploadObjectAsync(bucket, key, contentType, content, options, ct);
    }

    // Concurrent assembly of the same ordered parts must never overwrite an upload the processor is reading.
    public async Task<bool> TryCreateSourceAsync(Guid id, Stream file, CancellationToken ct)
    {
        var (storage, _) = await ClientsAsync(ct);
        try
        {
            await storage.UploadObjectAsync(UploadBucket, SourceKey(id), AyrFile.MediaType, file,
                new UploadObjectOptions { IfGenerationMatch = 0 }, cancellationToken: ct);
            return true;
        }
        catch (GoogleApiException error) when (error.HttpStatusCode == HttpStatusCode.PreconditionFailed)
        {
            return false;
        }
    }

    public async Task DownloadAsync(string bucket, string key, Stream destination,
        CancellationToken ct, long? start = null, long? end = null)
    {
        var (storage, _) = await ClientsAsync(ct);
        var options = start is null ? null : new DownloadObjectOptions
        {
            Range = new RangeHeaderValue(start, end)
        };
        await storage.DownloadObjectAsync(bucket, key, destination, options,
            cancellationToken: ct);
    }

    public async Task CopyAsync(string bucket, string from, string to, CancellationToken ct)
    {
        var (storage, _) = await ClientsAsync(ct);
        await storage.CopyObjectAsync(bucket, from, bucket, to, cancellationToken: ct);
    }

    public async Task<string> SignReadAsync(string bucket, string key, TimeSpan ttl,
        CancellationToken ct)
    {
        var (_, urlSigner) = await ClientsAsync(ct);
        return await urlSigner.SignAsync(bucket, key, ttl, HttpMethod.Get, cancellationToken: ct);
    }

    public async Task DeleteAsync(string bucket, string key, CancellationToken ct)
    {
        var (storage, _) = await ClientsAsync(ct);
        try { await storage.DeleteObjectAsync(bucket, key, cancellationToken: ct); }
        catch (GoogleApiException error) when (error.HttpStatusCode == HttpStatusCode.NotFound)
        { /* Deleting a missing object is idempotent. */ }
    }

    // A crash between the object write and the upload transaction leaves no row for
    // RetentionRepository to expire. Only the exact temporary names qualify, never releases.
    public async Task DeleteUntrackedUploadsAsync(AyrportDbContext db, DateTimeOffset cutoff, CancellationToken ct,
        bool partsOnly = false)
    {
        var (storage, _) = await ClientsAsync(ct);
        var prefixes = partsOnly ? new[] { "upload-parts/" } : ["uploads/", "media/", "audio/"];
        foreach (var prefix in prefixes)
            await foreach (var item in storage.ListObjectsAsync(UploadBucket, prefix).WithCancellation(ct))
            {
                if (!await IsUntrackedAsync(db, item, cutoff, ct)) continue;
                try
                {
                    await storage.DeleteObjectAsync(UploadBucket, item.Name,
                        new DeleteObjectOptions { IfGenerationMatch = item.Generation }, ct);
                }
                catch (GoogleApiException error) when (error.HttpStatusCode is HttpStatusCode.NotFound
                           or HttpStatusCode.PreconditionFailed)
                { /* Deleted or replaced since listing. A replacement gets a full retention period. */ }
            }
    }

    public static async Task<bool> IsUntrackedAsync(AyrportDbContext db, Google.Apis.Storage.v1.Data.Object item,
        DateTimeOffset cutoff, CancellationToken ct)
    {
        if (item.Generation is not > 0 || item.TimeCreatedDateTimeOffset is not { } created || created > cutoff)
            return false;
        var parts = item.Name.Split('/');
        if (parts.Length != 3 || !Guid.TryParseExact(parts[1], "N", out var id)) return false;
        if (item.Name == PartKey(id)) return true;
        if (item.Name == SourceKey(id) || item.Name == OutputKey(id))
            return !await db.WorkUploads.AnyAsync(u => u.Id == id, ct) &&
                !await db.WorkReleases.AnyAsync(r => r.Id == id, ct);
        if (item.Name == WorkMediaKeys.Source(id) || item.Name == WorkMediaKeys.Output(id))
            return !await db.WorkMedia.AnyAsync(m => m.Id == id, ct);
        return false;
    }

    public async Task DeleteReleaseAsync(Guid releaseId, CancellationToken ct)
    {
        var (storage, _) = await ClientsAsync(ct);
        foreach (var prefix in new[] { ReleaseKey(releaseId, ""), ReleaseEncodings.ObjectKey(releaseId, "") })
            await foreach (var item in storage.ListObjectsAsync(ReleaseBucket, prefix).WithCancellation(ct))
                await DeleteAsync(ReleaseBucket, item.Name, ct);
    }

    public async Task<string> SignWriteAsync(string bucket, string key, TimeSpan ttl,
        CancellationToken ct)
    {
        var (_, urlSigner) = await ClientsAsync(ct);
        return await urlSigner.SignAsync(bucket, key, ttl, HttpMethod.Put, cancellationToken: ct);
    }

    private static string Required(string? value, string name) => value is { Length: > 0 }
        ? value : throw new InvalidOperationException($"{name} is required for GCS storage.");

    private async Task<(StorageClient, UrlSigner)> ClientsAsync(CancellationToken ct)
    {
        if (client is { } ready && signer is { } signed) return (ready, signed);
        await initialization.WaitAsync(ct);
        try
        {
            if (client is { } existing && signer is { } current) return (existing, current);
            var credential = await GoogleCredential.GetApplicationDefaultAsync(ct);
            signer = UrlSigner.FromCredential(credential);
            client = await StorageClient.CreateAsync(credential);
            return (client, signer);
        }
        finally { initialization.Release(); }
    }

    public void Dispose()
    {
        client?.Dispose();
        initialization.Dispose();
    }
}
