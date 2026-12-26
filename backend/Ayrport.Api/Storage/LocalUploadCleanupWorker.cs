using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Storage;

/// <summary>Retains terminal local upload artifacts for one day, then reclaims their disk space.</summary>
public sealed class LocalUploadCleanupWorker(IServiceScopeFactory scopes, StoragePaths paths,
    TimeProvider clock, ILogger<LocalUploadCleanupWorker> logger) : BackgroundService
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await SweepAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Local upload cleanup failed"); }
            await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken);
        }
    }

    public async Task SweepAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var cutoff = clock.GetUtcNow() - Retention;
        if (Directory.Exists(paths.Parts))
            foreach (var part in Directory.EnumerateFiles(paths.Parts))
            {
                ct.ThrowIfCancellationRequested();
                if (Guid.TryParseExact(Path.GetFileName(part), "N", out _) &&
                    File.GetLastWriteTimeUtc(part) < cutoff.UtcDateTime)
                    File.Delete(part);
            }
        // A crash between assembly and saving the row can strand a version-8 source ZIP.
        var directory = Path.GetDirectoryName(paths.Upload(Guid.Empty))!;
        if (Directory.Exists(directory))
            foreach (var file in Directory.EnumerateFiles(directory, "*.zip"))
            {
                ct.ThrowIfCancellationRequested();
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id) && id.Version == 8 &&
                    file == paths.Upload(id) && File.GetLastWriteTimeUtc(file) < cutoff.UtcDateTime &&
                    !await db.GameUploads.AnyAsync(u => u.Id == id, ct))
                    File.Delete(file);
            }
        const int pageSize = 100;
        // Page through terminal records even after their files have gone. An already-clean
        // first page must not prevent later uploads from ever being reclaimed.
        for (var skip = 0; ; skip += pageSize)
        {
            var uploads = await db.GameUploads.AsNoTracking()
                .Where(u => (u.Status == GameUploadStatus.Ready || u.Status == GameUploadStatus.Failed) &&
                    (u.FinishedAt ?? u.CreatedAt) < cutoff)
                .OrderBy(u => u.CreatedAt).ThenBy(u => u.Id).Skip(skip).Take(pageSize)
                .Select(u => new { u.Id, HasRelease = db.GameReleases.Any(r => r.Id == u.Id) })
                .ToListAsync(ct);
            foreach (var upload in uploads)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    File.Delete(paths.Upload(upload.Id));
                    var staging = paths.Staging(upload.Id);
                    if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                    // Failed processing can leave verified bytes without a committed release.
                    // Ready releases remain governed by the publisher's release deletion flow.
                    if (!upload.HasRelease)
                        foreach (var release in new[] { paths.Release(upload.Id), paths.Encoded(upload.Id) })
                            if (Directory.Exists(release))
                                Directory.Delete(release, recursive: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(error, "Upload {UploadId} awaits local cleanup retry", upload.Id);
                }
            }
            if (uploads.Count < pageSize) return;
        }
    }
}
