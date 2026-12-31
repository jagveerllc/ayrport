using Ayrport.Application.Publishing;
using Ayrport.Format;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Storage;

/// <summary>
/// Uploaded packages (<see cref="IPackageUploadStorage"/>): a file under <c>Storage:Root</c> with local storage and
/// the local processor in Development, or the upload bucket's source object with GCS and processor Jobs. Any other
/// combination takes no uploads.
/// </summary>
public sealed partial class PackageUploadStorage(
    IOptions<StorageOptions> storage, IOptions<ProcessingOptions> processing, IHostEnvironment environment,
    IServiceProvider services, AssemblyScratch scratchRoom) : IPackageUploadStorage
{
    private bool Local => storage.Value.Mode == StorageMode.Local &&
        processing.Value.Mode == ProcessingMode.Local && environment.IsDevelopment();

    private bool Hosted => storage.Value.Mode == StorageMode.Gcs && processing.Value.Mode == ProcessingMode.Job;

    public bool CanUpload => Local || Hosted;

    public Task<StoredPackage> StoreAsync(Guid uploadId, Stream body, long maxBytes, CancellationToken ct = default) =>
        StoreAsync(uploadId, body, maxBytes, part: false, ct);

    public Task<StoredPackage> StorePartAsync(Guid key, Stream body, long maxBytes, CancellationToken ct) =>
        StoreAsync(key, body, maxBytes, part: true, ct);

    public async Task<StoredPackage> MakeAsync(Guid uploadId, Func<Stream, CancellationToken, Task> write, long maxBytes,
        CancellationToken ct = default)
    {
        using var turn = await scratchRoom.EnterAsync(AssemblyScratch.Wait, ct);
        if (turn is null) return new StoredPackage(PackageStoreOutcome.Busy);
        await using var file = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        try { await write(new BoundedFileWriteStream(file, maxBytes), ct); }
        catch (InvalidDataException) { return new StoredPackage(PackageStoreOutcome.TooLarge); }
        file.Position = 0;
        return await StoreAsync(uploadId, file, maxBytes, ct);
    }

    private Task<StoredPackage> StoreAsync(Guid uploadId, Stream body, long maxBytes, bool part, CancellationToken ct) =>
        Local ? StoreLocallyAsync(uploadId, body, maxBytes, part, ct) : StoreInBucketAsync(uploadId, body, maxBytes, part, ct);

    private async Task<StoredPackage> StoreLocallyAsync(Guid uploadId, Stream body, long maxBytes, bool part,
        CancellationToken ct)
    {
        var paths = services.GetRequiredService<StoragePaths>();
        var path = part ? paths.Part(uploadId) : paths.Upload(uploadId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var content = new UploadBodyStream(body, maxBytes);
        try
        {
            if (!await content.HasContentAsync(ct))
                return new StoredPackage(PackageStoreOutcome.Empty);
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous))
                await content.CopyToAsync(output, ct);
            return new StoredPackage(PackageStoreOutcome.Stored, content.Bytes, content.Sha256(),
                Path.GetRelativePath(paths.Root, path));
        }
        catch (UploadTooLargeException)
        {
            File.Delete(path);
            return new StoredPackage(PackageStoreOutcome.TooLarge);
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    /// <summary>
    /// Straight into the bucket, hashed on the way, so concurrent uploads never fill the pod's disk. The bucket has no
    /// object until the whole body arrived.
    /// </summary>
    private async Task<StoredPackage> StoreInBucketAsync(Guid uploadId, Stream body, long maxBytes, bool part,
        CancellationToken ct)
    {
        var bucket = services.GetRequiredService<IProcessingStorage>();
        var key = part ? GcsWorkStorage.PartKey(uploadId) : GcsWorkStorage.SourceKey(uploadId);
        await using var content = new UploadBodyStream(body, maxBytes);
        if (!await content.HasContentAsync(ct))
            return new StoredPackage(PackageStoreOutcome.Empty);
        try
        {
            await bucket.UploadAsync(bucket.UploadBucket, key, content,
                part ? "application/octet-stream" : AyrFile.MediaType, ct);
            return new StoredPackage(PackageStoreOutcome.Stored, content.Bytes, content.Sha256(), key);
        }
        catch (UploadTooLargeException)
        {
            return new StoredPackage(PackageStoreOutcome.TooLarge);
        }
        catch
        {
            // The answer to the last chunk can be lost after the object was made.
            await DeleteSourceAsync(key);
            throw;
        }
    }

    public async Task DiscardAsync(Guid uploadId, CancellationToken ct = default)
    {
        if (Local)
        {
            // Before the first upload there is no folder either.
            var path = services.GetRequiredService<StoragePaths>().Upload(uploadId);
            if (File.Exists(path)) File.Delete(path);
        }
        else
            await DeleteSourceAsync(GcsWorkStorage.SourceKey(uploadId));
    }

    private async Task DeleteSourceAsync(string key, CancellationToken ct = default)
    {
        var bucket = services.GetRequiredService<IProcessingStorage>();
        try
        {
            await bucket.DeleteAsync(bucket.UploadBucket, key, ct);
        }
        catch (Exception) { /* Best effort; the request's own failure is what the caller needs. */ }
    }
}
