using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Storage;

/// <summary>What one release cleanup sweep removed.</summary>
public sealed record ReleaseCleanupResult(int Releases, int Files, long Bytes);

/// <summary>
/// Finishes the deletion of invalidated releases (removed by an editor, a retired work, or the retention policy):
/// their files from storage first, then their file rows, which is what frees their retained bytes. Idempotent:
/// deleting a missing file or object succeeds, and a release whose rows are gone isn't seen again.
/// </summary>
public sealed class ReleaseFileCleanup(IServiceScopeFactory scopes, IOptions<StorageOptions> storage,
    ILogger<ReleaseFileCleanup> logger)
{
    public async Task<ReleaseCleanupResult> SweepAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        return await SweepAsync(scope.ServiceProvider, ct);
    }

    internal async Task<ReleaseCleanupResult> SweepAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AyrportDbContext>();
        var releases = await db.WorkReleases.AsNoTracking()
            .Where(r => !r.IsValidated && db.ReleaseFiles.Any(f => f.ReleaseId == r.Id))
            .OrderBy(r => r.CreatedAt).Take(10).Select(r => r.Id).ToListAsync(ct);
        var result = new ReleaseCleanupResult(0, 0, 0);
        foreach (var releaseId in releases)
        {
            try
            {
                var files = await db.ReleaseFiles.AsNoTracking()
                    .Where(f => f.ReleaseId == releaseId).Select(f => new { f.Path, f.Bytes, f.BrotliBytes })
                    .ToListAsync(ct);
                if (storage.Value.Mode == StorageMode.Gcs)
                {
                    var gcs = services.GetRequiredService<GcsWorkStorage>();
                    foreach (var file in files)
                    {
                        if (file.BrotliBytes is not null)
                            await gcs.DeleteAsync(gcs.ReleaseBucket, ReleaseEncodings.ObjectKey(releaseId, file.Path),
                                ct);
                        await gcs.DeleteAsync(gcs.ReleaseBucket, GcsWorkStorage.ReleaseKey(releaseId, file.Path), ct);
                    }
                }
                else if (storage.Value.Mode == StorageMode.Local)
                {
                    var paths = services.GetRequiredService<StoragePaths>();
                    foreach (var path in new[] { paths.Encoded(releaseId), paths.Release(releaseId) })
                        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                }
                else return result;
                await db.ReleaseFiles.Where(f => f.ReleaseId == releaseId).ExecuteDeleteAsync(ct);
                result = new ReleaseCleanupResult(result.Releases + 1, result.Files + files.Count,
                    result.Bytes + files.Sum(f => f.Bytes));
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Release {ReleaseId} awaits cleanup retry", releaseId);
            }
        }
        return result;
    }
}

/// <summary>Runs <see cref="ReleaseFileCleanup"/> every minute.</summary>
public sealed class ReleaseCleanupWorker(ReleaseFileCleanup cleanup, ILogger<ReleaseCleanupWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await cleanup.SweepAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Release cleanup failed"); }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
