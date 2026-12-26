using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts.Problems;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Storage;

/// <summary>
/// Dispatches credentialless processor Jobs, verifies their output and commits releases and game media
/// (<see cref="HostedPackageProcessing"/>, <see cref="HostedMediaProcessing"/>).
/// </summary>
public sealed class HostedProcessingWorker(
    IServiceScopeFactory scopes, HostedPackageProcessing packages, HostedMediaProcessing media,
    TimeProvider clock, ILogger<HostedProcessingWorker> logger) : BackgroundService
{
    private int processingOffset;
    private DateTimeOffset nextArtifactSweep;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
                var pending = await db.GameUploads.AsNoTracking()
                    .Where(u => u.Status == GameUploadStatus.Pending)
                    .OrderBy(u => u.CreatedAt).Take(25).Select(u => u.Id)
                    .ToListAsync(stoppingToken);
                var processing = await db.GameUploads.AsNoTracking()
                    .Where(u => u.Status == GameUploadStatus.Processing)
                    .OrderBy(u => u.CreatedAt).Skip(processingOffset).Take(25)
                    .Select(u => u.Id).ToListAsync(stoppingToken);
                if (processing.Count == 0 && processingOffset > 0)
                {
                    processingOffset = 0;
                    processing = await db.GameUploads.AsNoTracking()
                        .Where(u => u.Status == GameUploadStatus.Processing)
                        .OrderBy(u => u.CreatedAt).Take(25).Select(u => u.Id)
                        .ToListAsync(stoppingToken);
                }
                processingOffset += processing.Count;
                foreach (var id in pending.Concat(processing).Distinct())
                {
                    try { await packages.ProcessOneAsync(id, stoppingToken); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                    catch (AccountsUnavailableException error)
                    { logger.LogWarning(error, "Processing awaits control-plane access checks"); }
                    catch (Exception error)
                    { logger.LogError(error, "Hosted processing failed for upload {UploadId}", id); }
                }
                foreach (var id in await media.ListActiveAsync(stoppingToken))
                {
                    try { await media.ProcessOneAsync(id, stoppingToken); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                    catch (Exception error)
                    { logger.LogError(error, "Hosted processing failed for game media {MediaId}", id); }
                }
                // Once a minute, the upload bucket's leftovers: uploads whose objects outlived their result.
                if (clock.GetUtcNow() >= nextArtifactSweep)
                {
                    nextArtifactSweep = clock.GetUtcNow().AddMinutes(1);
                    await packages.SweepArtifactsAsync(stoppingToken);
                    await media.SweepArtifactsAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Hosted processing loop failed"); }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }
}
