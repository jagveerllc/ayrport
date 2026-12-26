using System.Net;
using System.Security.Cryptography;
using Ayrport.Application.Publishing;
using Google;

namespace Ayrport.Api.Storage;

public sealed partial class PackageUploadStorage
{
    // Read each immutable part into the same bounded scratch file, never a complete ZIP in RAM.
    // Only the checksum-verified file becomes a source object, using a create-only write on every replica.
    public async Task<StoredPackage> AssembleAsync(Guid uploadId, Guid[] keys, string sha256, long maxBytes,
        CancellationToken ct)
    {
        var paths = Local ? services.GetRequiredService<StoragePaths>() : null;
        var bucket = Local ? null : services.GetRequiredService<GcsGameStorage>();
        using var turn = await scratchRoom.EnterAsync(AssemblyScratch.Wait, ct);
        if (turn is null)
            return new(PackageStoreOutcome.Busy);
        if (paths != null) Directory.CreateDirectory(paths.Parts);
        var scratch = paths?.Part(Guid.NewGuid()) ?? Path.GetTempFileName();
        try
        {
            long bytes;
            await using (var file = new FileStream(scratch, paths != null ? FileMode.CreateNew : FileMode.Create,
                FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                await using var destination = new BoundedFileWriteStream(file, maxBytes);
                foreach (var key in keys)
                {
                    var start = file.Position;
                    try
                    {
                        if (bucket != null)
                            await bucket.DownloadAsync(bucket.UploadBucket, GcsGameStorage.PartKey(key), destination, ct);
                        else
                        {
                            await using var part = File.OpenRead(paths!.Part(key));
                            await part.CopyToAsync(destination, ct);
                        }
                    }
                    catch (FileNotFoundException) { return new(PackageStoreOutcome.InvalidParts); }
                    catch (GoogleApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
                    {
                        return new(PackageStoreOutcome.InvalidParts);
                    }
                    catch (InvalidDataException) { return new(PackageStoreOutcome.TooLarge); }
                    if (file.Position - start is <= 0 or > UploadParts.MaxBytes)
                        return new(PackageStoreOutcome.InvalidParts);
                }

                bytes = file.Length;
                file.Position = 0;
                if (Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct)) != sha256)
                    return new(PackageStoreOutcome.InvalidParts);
                if (bucket != null)
                {
                    file.Position = 0;
                    if (!await bucket.TryCreateSourceAsync(uploadId, file, ct))
                        return new(PackageStoreOutcome.Conflict);
                    return new(PackageStoreOutcome.Stored, bytes, sha256, GcsGameStorage.SourceKey(uploadId));
                }
            }
            var upload = paths!.Upload(uploadId);
            Directory.CreateDirectory(Path.GetDirectoryName(upload)!);
            // Use exclusive creation. A check followed by a rename can replace a concurrent winner on Unix.
            FileStream output;
            try { output = new FileStream(upload, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException) when (File.Exists(upload)) { return new(PackageStoreOutcome.Conflict); }
            try
            {
                await using (output)
                {
                    await using var source = File.OpenRead(scratch);
                    await source.CopyToAsync(output, ct);
                }
            }
            catch
            {
                File.Delete(upload);
                throw;
            }
            return new(PackageStoreOutcome.Stored, bytes, sha256, Path.GetRelativePath(paths.Root, upload));
        }
        finally { File.Delete(scratch); }
    }

    public async Task DiscardPartsAsync(Guid[] keys)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        foreach (var key in keys)
        {
            if (timeout.IsCancellationRequested) break;
            if (Local)
            {
                try { File.Delete(services.GetRequiredService<StoragePaths>().Part(key)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // LocalUploadCleanupWorker retries abandoned part cleanup.
                }
            }
            else await DeleteSourceAsync(GcsGameStorage.PartKey(key), timeout.Token);
        }
    }
}
