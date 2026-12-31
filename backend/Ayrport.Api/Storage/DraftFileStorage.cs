using System.Net;
using Ayrport.Api.Delivery;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Google;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Storage;

/// <summary>
/// The pictures and sounds of stories that are being written, as their editors sent them. Nobody has checked them, so only
/// those editors get them, as downloads. The private release bucket keeps them, because the upload bucket forgets.
/// </summary>
public sealed class DraftFileStorage(IServiceProvider services, IOptions<StorageOptions> options) : IDraftFiles
{
    private IProcessingStorage Cloud => services.GetRequiredService<IProcessingStorage>();
    private bool Local => options.Value.Mode == StorageMode.Local;
    public bool Enabled => options.Value.Mode != StorageMode.Disabled;
    internal static string Key(Guid id) => $"drafts/{id:N}";
    private string FilePath(Guid id) => Path.Combine(services.GetRequiredService<StoragePaths>().Root, Key(id));

    public async Task<DraftFileSave> SaveAsync(Guid id, Stream content, long bytes, string sha256, CancellationToken ct = default)
    {
        await using var body = new UploadBodyStream(content, bytes);
        try
        {
            if (Local)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath(id))!);
                await using var file = File.Create(FilePath(id));
                await body.CopyToAsync(file, ct);
            }
            else await Cloud.UploadAsync(Cloud.ReleaseBucket, Key(id), body, "application/octet-stream", ct);
        }
        catch (UploadTooLargeException) { return DraftFileSave.TooLarge; }
        return body.Bytes == bytes && body.Sha256() == sha256 ? DraftFileSave.Saved : DraftFileSave.Different;
    }

    public async Task CopyAsync(Guid id, Stream destination, CancellationToken ct = default, long? start = null, long? end = null)
    {
        if (!Local)
        {
            await Cloud.DownloadAsync(Cloud.ReleaseBucket, Key(id), destination, ct, start, end);
            return;
        }
        await using var file = File.OpenRead(FilePath(id));
        file.Position = start ?? 0;
        await StreamCopyOperation.CopyToAsync(file, destination, end is null ? null : end - file.Position + 1, ct);
    }

    public async Task<long?> SharedAsync(string sha256, CancellationToken ct = default)
    {
        if (!services.GetRequiredService<WorkDeliverySettings>().SharedLibraries.ContainsKey(sha256)) return null;
        var (library, _) = await services.GetRequiredService<SharedLibraryStore>().OpenAsync(sha256, acceptsBrotli: false, ct);
        await using (library) return library?.Length;
    }

    public async Task<bool> TakeAsync(Guid id, StoredFile from, CancellationToken ct = default)
    {
        var key = from.ReleaseId is { } release ? GcsWorkStorage.ReleaseKey(release, from.Path!) : SharedLibraryStore.Key(from.Sha256);
        try
        {
            if (Local)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath(id))!);
                File.Copy(Path.Combine(services.GetRequiredService<StoragePaths>().Root, key), FilePath(id));
            }
            else await Cloud.CopyAsync(Cloud.ReleaseBucket, key, Key(id), ct);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (GoogleApiException error) when (error.HttpStatusCode == HttpStatusCode.NotFound) { return false; }
    }

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        if (!Local) return Cloud.DeleteAsync(Cloud.ReleaseBucket, Key(id), ct);
        if (File.Exists(FilePath(id))) File.Delete(FilePath(id));
        return Task.CompletedTask;
    }
}

/// <summary>Removes the files that no draft uses any more: from storage first, then their rows, which frees their bytes.</summary>
public sealed class DraftFileCleanup(IServiceScopeFactory scopes, IDraftFiles files, TimeProvider clock,
    ILogger<DraftFileCleanup> logger)
{
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var now = clock.GetUtcNow();
        var removed = 0;
        foreach (var id in await db.WorkDraftFiles.AsNoTracking().Where(f => f.ExpiresAt < now)
            .OrderBy(f => f.ExpiresAt).Take(100).Select(f => f.Id).ToListAsync(ct))
        {
            try
            {
                await files.DeleteAsync(id, ct);
                removed += await db.WorkDraftFiles.Where(f => f.Id == id).ExecuteDeleteAsync(ct);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Draft file {FileId} awaits cleanup retry", id);
            }
        }
        return removed + await SweepAssetsAsync(db, now, ct);
    }

    private async Task<int> SweepAssetsAsync(AyrportDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        await db.WorkspaceAssets.Where(a => a.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        var orphaned = db.WorkspaceBlobs.Where(b => !db.WorkspaceAssets.Any(a =>
            a.WorkspaceId == b.WorkspaceId && a.BlobId == b.Id));
        var removed = 0;
        foreach (var blob in await orphaned.AsNoTracking().Take(100).ToListAsync(ct))
        {
            try
            {
                // A new reservation for the same digest can reuse this object right up to deletion.
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await WorkspaceQuotaLock.AcquireAsync(db, blob.WorkspaceId, ct);
                var unused = orphaned.Where(b => b.WorkspaceId == blob.WorkspaceId && b.Id == blob.Id);
                if (!await unused.AnyAsync(ct)) continue;
                await files.DeleteAsync(blob.Id, ct);
                var count = await unused.ExecuteDeleteAsync(ct);
                await tx.CommitAsync(ct);
                removed += count;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Workspace blob {BlobId} awaits cleanup retry", blob.Id);
            }
        }
        return removed;
    }
}
