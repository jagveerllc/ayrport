using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts.Problems;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Storage;

/// <summary>
/// Development-only processor runner, for game packages and game media in turn. The child receives no
/// application environment. Hosted processing uses a separate restricted Job with one-upload object capabilities.
/// Every status change is conditional on the status read (<see cref="UploadTransitions"/>), as hosted processing's.
/// </summary>
public sealed class LocalProcessingWorker(
    IServiceScopeFactory scopes, StoragePaths paths, IOptions<ProcessingOptions> processing,
    IHostEnvironment environment, LocalMediaProcessing media, TimeProvider clock,
    ILogger<LocalProcessingWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // One of each per pass, so neither kind of upload waits behind a queue of the other.
                var worked = await ProcessOneAsync(stoppingToken);
                worked |= await media.ProcessNextAsync(stoppingToken);
                if (worked) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Local processor loop failed"); }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task<bool> ProcessOneAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var committer = ReleaseCommitter.For(scope.ServiceProvider, clock, logger);
        var stale = clock.GetUtcNow().AddMinutes(-10);
        var upload = await db.GameUploads.AsNoTracking()
            .Where(u => u.Status == GameUploadStatus.Pending ||
                u.Status == GameUploadStatus.Processing && u.StartedAt < stale)
            .OrderBy(u => u.CreatedAt).FirstOrDefaultAsync(ct);
        if (upload is null) return false;
        // Taken as found, or not at all: it may have expired or been taken since.
        if (!await UploadTransitions.StartAsync(db, upload.Id, upload.Status, upload.StartedAt, clock.GetUtcNow(), ct))
            return true;

        try
        {
            var releaseId = upload.Id;
            var releaseDirectory = paths.Release(releaseId);
            var kind = await committer.KindAsync(upload, ct);
            if (!Directory.Exists(releaseDirectory))
            {
                var staging = paths.Staging(upload.Id);
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
                Directory.CreateDirectory(paths.Root);
                await RunProcessorAsync(paths.Upload(upload.Id), staging, ct);
                var staged = await ProcessedOutputVerifier.VerifyAsync(staging, upload.ArchiveSha256, ct);
                staged.Declarations.RequireCompatible(kind);
                Directory.CreateDirectory(Path.GetDirectoryName(releaseDirectory)!);
                Directory.Move(staging, releaseDirectory);
            }
            var package = await ProcessedOutputVerifier.VerifyAsync(releaseDirectory, upload.ArchiveSha256, ct);
            package.Declarations.RequireCompatible(kind);
            // Compressed copies of the verified files, before the quota lock: it takes seconds for a large game.
            var brotli = await EncodeAsync(releaseId, releaseDirectory, package, ct);
            var rights = await committer.RightsAsync(upload, ct);
            await using var commit = await db.Database.BeginTransactionAsync(ct);
            await committer.CommitAsync(upload, package, brotli, Path.GetRelativePath(paths.Root, releaseDirectory),
                rights, ct);
            await commit.CommitAsync(ct);
            logger.LogInformation("Validated upload {UploadId} for game {GameId}", upload.Id, upload.GameId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (AccountsUnavailableException error)
        {
            // A validated package remains retryable when the authority is temporarily down.
            logger.LogWarning(error, "Upload {UploadId} awaits a control-plane access check", upload.Id);
            db.ChangeTracker.Clear();
            await UploadTransitions.RequeueAsync(db, upload.Id, ct);
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
        }
        catch (Exception error)
        {
            if (!await committer.RefuseAsync(upload.Id, error, ct))
            {
                logger.LogWarning(error, "Upload {UploadId} failed processing", upload.Id);
                await committer.FailAsync(upload.Id, PackageRejections.ProcessingFailed, ct);
            }
            // Its files belong to no release, unless only the answer to the commit got lost. A shutdown right after
            // the failure was recorded doesn't leave them for the cleanup worker.
            if (!await db.GameReleases.AnyAsync(r => r.Id == upload.Id, CancellationToken.None)) DeleteFiles(upload.Id);
        }
        return true;
    }

    /// <summary>
    /// Writes the release's Brotli copies under <see cref="StoragePaths.Encoded"/>, afresh on every attempt (a retry
    /// after a control-plane outage, or a restart, finds an earlier attempt's copies).
    /// </summary>
    private async Task<IReadOnlyDictionary<string, long>> EncodeAsync(Guid releaseId, string releaseDirectory,
        ProcessedPackage package, CancellationToken ct)
    {
        var encoded = paths.Encoded(releaseId);
        var scratch = encoded + ".tmp";
        foreach (var directory in new[] { encoded, scratch })
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        return await ReleaseEncodings.EncodeAsync(releaseDirectory, package.Files, scratch,
            (file, temporary, _) =>
            {
                var target = ReleaseEncodings.LocalPath(paths, releaseId, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(temporary, target);
                return Task.CompletedTask;
            }, ct);
    }

    /// <summary>What a failed upload left: the processor's output, and files moved into place before the commit.</summary>
    private void DeleteFiles(Guid uploadId)
    {
        foreach (var directory in new[] { paths.Staging(uploadId), paths.Release(uploadId), paths.Encoded(uploadId) })
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
            catch (IOException error)
            {
                logger.LogWarning(error, "The files of the failed upload {UploadId} stay in {Directory}", uploadId, directory);
            }
    }

    private Task RunProcessorAsync(string archive, string staging, CancellationToken ct) =>
        LocalProcessor.RunAsync(LocalProcessor.Resolve(processing.Value, environment), [archive, staging],
            paths.Root, TimeSpan.FromMinutes(5), ct);
}
