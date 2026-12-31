using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts.Problems;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Storage;

/// <summary>
/// Development-only processor runner, for .ayr files and pictures in turn. The child receives no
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
        var upload = await db.WorkUploads.AsNoTracking()
            .Where(u => u.Status == WorkUploadStatus.Pending ||
                u.Status == WorkUploadStatus.Processing && u.StartedAt < stale)
            .OrderBy(u => u.CreatedAt).FirstOrDefaultAsync(ct);
        if (upload is null) return false;
        // Taken as found, or not at all: it may have expired or been taken since.
        if (!await UploadTransitions.StartAsync(db, upload.Id, upload.Status, upload.StartedAt, clock.GetUtcNow(), ct))
            return true;

        try
        {
            var (staging, release) = (paths.Staging(upload.Id), paths.Release(upload.Id));
            // What an attempt before left, which a stopped program or an unavailable control plane ended.
            foreach (var directory in new[] { staging, release })
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            Directory.CreateDirectory(staging);
            var (tar, original) = (Path.Combine(staging, "output.tar"), paths.Upload(upload.Id));
            await LocalProcessor.RunAsync(LocalProcessor.Resolve(processing.Value, environment), [original, tar],
                paths.Root, TimeSpan.FromMinutes(5), ct);
            var taken = await ProcessorOutput.TakeAsync(tar, original, upload.ArchiveSha256, release, Path.Combine(staging, "work.ayr"), ct);
            await committer.RequireRoomAsync(upload, taken.Work, await committer.RightsAsync(upload, ct), ct);
            var cover = await committer.SendCoverAsync(upload, taken.Work, release, ct);
            foreach (var (from, to) in new[] { (taken.Package, ReleasePackages.Work), (taken.Source, ReleasePackages.Source) })
                if (from is not null)
                {
                    var target = Path.Combine(release, to.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(from, target);
                }
            Directory.Delete(staging, recursive: true);
            // Compressed copies of the checked files, before the quota lock: it takes seconds for a large work.
            var brotli = await EncodeAsync(upload.Id, release, taken.Work, ct);
            var rights = await committer.RightsAsync(upload, ct);
            await using var commit = await db.Database.BeginTransactionAsync(ct);
            var version = await committer.CommitAsync(upload, taken.Work, cover, brotli, Path.GetRelativePath(paths.Root, release), rights, ct);
            await commit.CommitAsync(ct);
            // The title had this version already.
            if (version != upload.Id) DeleteFiles(upload.Id);
            logger.LogInformation("Upload {UploadId} is version {ReleaseId}", upload.Id, version);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (AccountsUnavailableException error)
        {
            // A checked file remains retryable when the authority is temporarily down.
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
            if (!await db.WorkReleases.AnyAsync(r => r.Id == upload.Id, CancellationToken.None)) DeleteFiles(upload.Id);
        }
        finally { await committer.DropCoverAsync(); }
        return true;
    }

    /// <summary>
    /// Writes the release's Brotli copies under <see cref="StoragePaths.Encoded"/>, afresh on every attempt (a retry
    /// after a control-plane outage, or a restart, finds an earlier attempt's copies).
    /// </summary>
    private async Task<IReadOnlyDictionary<string, long>> EncodeAsync(Guid releaseId, string releaseDirectory,
        CheckedWork work, CancellationToken ct)
    {
        var encoded = paths.Encoded(releaseId);
        var scratch = encoded + ".tmp";
        foreach (var directory in new[] { encoded, scratch })
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        return await ReleaseEncodings.EncodeAsync(releaseDirectory, work.Files, scratch,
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
}
