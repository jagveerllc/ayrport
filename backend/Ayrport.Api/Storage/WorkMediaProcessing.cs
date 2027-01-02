using Jagveer.Platform.Contracts.Problems;
using System.Formats.Tar;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using static Ayrport.Api.Storage.MediaCommits;
using Ayrport.Application.Publishing;

namespace Ayrport.Api.Storage;

/// <summary>Runs the processor on one image, writing a new output directory.</summary>
public interface IMediaProcessorRunner
{
    Task RunAsync(string source, string outputDirectory, MediaProfile profile, CancellationToken ct);
}

/// <summary>Development: the processor as a child process with an empty environment, as for work packages.</summary>
public sealed class ChildProcessMediaRunner(
    IOptions<ProcessingOptions> processing, IHostEnvironment environment, StoragePaths paths) : IMediaProcessorRunner
{
    public Task RunAsync(string source, string outputDirectory, MediaProfile profile, CancellationToken ct) =>
        LocalProcessor.RunAsync(LocalProcessor.Resolve(processing.Value, environment),
            ["--media", profile.Argument(), source, outputDirectory],
            paths.Root, TimeSpan.FromMinutes(2), ct);
}

/// <summary>What both media pipelines share.</summary>
internal static class MediaCommits
{
    /// <summary>The owning workspace's <c>retained_bytes_mb</c>, read now; a control-plane outage throws. Null for no limit.</summary>
    public static async Task<int?> RetainedLimitAsync(IServiceProvider services, WorkMediaPipeline pipeline,
        Guid mediaId, CancellationToken ct)
    {
        if (await pipeline.WorkspaceOfAsync(mediaId, ct) is not { } workspace) return null;
        var entitlement = await services.GetRequiredService<IWorkspaceEntitlements>().GetAsync(workspace, ct);
        return entitlement?.Limit("retained_bytes_mb");
    }

    /// <summary>
    /// Makes an image whose renditions are in place visible. When it can't be (deleted meanwhile, no room for it, or
    /// a title that a moderator hid), <paramref name="discard"/> removes them before the reason is recorded.
    /// </summary>
    public static async Task<bool> CommitAsync(WorkMediaPipeline pipeline, Guid mediaId, MediaInventory inventory,
        int? limitMb, Func<Task> discard, DateTimeOffset now, CancellationToken ct)
    {
        var outcome = await pipeline.CommitReadyAsync(mediaId, inventory, limitMb, now, ct);
        if (outcome == MediaCommitOutcome.Committed) return true;
        await discard();
        if (outcome is MediaCommitOutcome.QuotaExceeded or MediaCommitOutcome.Hidden)
            await pipeline.MarkFailedAsync(mediaId, outcome == MediaCommitOutcome.Hidden
                ? "title-hidden" : PackageRejections.RetainedQuotaExceeded, now, ct);
        return false;
    }
}

/// <summary>
/// Development's media pipeline: run the processor, verify its output without decoding, move the renditions into
/// place and commit them (making them visible and bumping the work's metadata revision), or record why it failed.
/// </summary>
public sealed class LocalMediaProcessing(
    IServiceScopeFactory scopes, LocalWorkMediaStorage storage, IMediaProcessorRunner runner, TimeProvider clock,
    ILogger<LocalMediaProcessing> logger)
{
    /// <summary>Processes the oldest waiting upload. False when there was none.</summary>
    public async Task<bool> ProcessNextAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var pipeline = new WorkMediaPipeline(scope.ServiceProvider.GetRequiredService<AyrportDbContext>(),
            scope.ServiceProvider.GetService<FoundingCatalogOptions>());
        var media = await pipeline.ClaimNextAsync(clock.GetUtcNow(), TimeSpan.FromMinutes(10), ct);
        if (media is null)
            return false;
        var staging = storage.StagingPath(media.Id);
        var target = storage.RenditionDirectory(media.Id);
        var profile = media.Kind.Profile(media.SourceFormat);
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            Directory.CreateDirectory(Path.GetDirectoryName(staging)!);
            await runner.RunAsync(storage.SourcePath(media.Id), staging, profile, ct);
            var processed = await ProcessedMediaVerifier.VerifyAsync(staging, profile, media.SourceWidth,
                media.SourceHeight, ct, media.SourceFormat);
            if (processed.RejectionCode is { } code)
                await pipeline.MarkFailedAsync(media.Id, code, clock.GetUtcNow(), ct);
            else
            {
                var limit = await RetainedLimitAsync(scope.ServiceProvider, pipeline, media.Id, ct);
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                Directory.CreateDirectory(target);
                foreach (var rendition in processed.Inventory!.Renditions)
                    File.Move(Path.Combine(staging, ProcessedMediaVerifier.FileName(rendition.Name, media.SourceFormat.IsSvg())),
                        Path.Combine(target, ProcessedMediaVerifier.FileName(rendition.Name, media.SourceFormat.IsSvg())));
                if (await CommitAsync(pipeline, media.Id, processed.Inventory, limit, () =>
                    {
                        Directory.Delete(target, recursive: true);
                        return Task.CompletedTask;
                    }, clock.GetUtcNow(), ct))
                    logger.LogInformation("Work media {MediaId} is ready", media.Id);
            }
            File.Delete(storage.SourcePath(media.Id));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (AccountsUnavailableException error)
        {
            // The limit can't be read: the upload stays Processing and is taken again once it is stale.
            logger.LogWarning(error, "Work media {MediaId} awaits a control-plane limit check", media.Id);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Work media {MediaId} failed processing", media.Id);
            await pipeline.MarkFailedAsync(media.Id, PackageRejections.ProcessingFailed, clock.GetUtcNow(), CancellationToken.None);
            File.Delete(storage.SourcePath(media.Id));
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
        return true;
    }
}

/// <summary>
/// The processing worker's media pipeline: one restricted Job per image with two signed URLs, then the same
/// verification as locally on the Job's TAR, renditions copied to the release bucket, and the commit. A Job is
/// deleted as soon as its result is recorded, so media Jobs don't hold the processor namespace's Job quota. An image that
/// still fails after <see cref="HostedPackageProcessing.MaxProcessingTime"/> ends as failed, as a package does.
/// </summary>
public sealed class HostedMediaProcessing(
    IServiceScopeFactory scopes, ProcessorJobs jobs, IProcessingStorage storage, TimeProvider clock,
    ILogger<HostedMediaProcessing> logger)
{
    private const long MaxOutputBytes = 3 * WorkMediaLimits.MaxRenditionBytes + 256 * 1024;

    /// <summary>False when every place for a Job is taken, so the image waits.</summary>
    public async Task<bool> ProcessOneAsync(Guid mediaId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var pipeline = new WorkMediaPipeline(scope.ServiceProvider.GetRequiredService<AyrportDbContext>(),
            scope.ServiceProvider.GetService<FoundingCatalogOptions>());
        var media = await pipeline.GetActiveAsync(mediaId, ct);
        if (media is null || !await pipeline.StartAsync(media, clock.GetUtcNow(), ct))
            return true;
        try { return await AttemptAsync(scope.ServiceProvider, pipeline, media, ct); }
        catch (Exception error) when (!ct.IsCancellationRequested &&
            media.StartedAt < clock.GetUtcNow() - HostedPackageProcessing.MaxProcessingTime)
        {
            logger.LogError(error, "Work media {MediaId} still fails after {Time}", media.Id, HostedPackageProcessing.MaxProcessingTime);
            await pipeline.MarkFailedAsync(media.Id, PackageRejections.ProcessingFailed, clock.GetUtcNow(), ct);
            await FinishAsync(media.Id, ProcessorJobs.MediaName(media.Id), ct);
            return true;
        }
    }

    private async Task<bool> AttemptAsync(IServiceProvider services, WorkMediaPipeline pipeline, WorkMediaRecord media,
        CancellationToken ct)
    {
        var name = ProcessorJobs.MediaName(media.Id);
        var profile = media.Kind.Profile(media.SourceFormat);
        var state = await jobs.GetAsync(name, ct);
        if (state == ProcessorJobState.Missing)
        {
            var source = await storage.SignReadAsync(storage.UploadBucket, WorkMediaKeys.Source(media.Id),
                TimeSpan.FromMinutes(30), ct);
            var output = await storage.SignWriteAsync(storage.UploadBucket, WorkMediaKeys.Output(media.Id),
                TimeSpan.FromMinutes(30), ct);
            if (await jobs.CreateAsync(name, ["--media-remote", profile.Argument(), source, output], ct)) return true;
            await pipeline.RequeueAsync(media.Id, ct);
            return false;
        }
        if (state == ProcessorJobState.Running)
            return true;
        if (state == ProcessorJobState.Failed)
        {
            await pipeline.MarkFailedAsync(media.Id, PackageRejections.ProcessingFailed, clock.GetUtcNow(), ct);
            await FinishAsync(media.Id, name, ct);
            return true;
        }

        var scratch = Path.Combine(Path.GetTempPath(), "ayrport-media-" + media.Id.ToString("N"));
        var tarPath = scratch + ".tar";
        try
        {
            Directory.CreateDirectory(scratch);
            await using (var output = new BoundedFileWriteStream(new FileStream(tarPath, FileMode.Create,
                FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous), MaxOutputBytes))
                await storage.DownloadAsync(storage.UploadBucket, WorkMediaKeys.Output(media.Id), output, ct);
            await MediaArtifactExtractor.ExtractAsync(tarPath, scratch, ct);
            var processed = await ProcessedMediaVerifier.VerifyAsync(scratch, profile, media.SourceWidth,
                media.SourceHeight, ct, media.SourceFormat);
            if (processed.RejectionCode is { } code)
                await pipeline.MarkFailedAsync(media.Id, code, clock.GetUtcNow(), ct);
            else
            {
                var limit = await RetainedLimitAsync(services, pipeline, media.Id, ct);
                foreach (var rendition in processed.Inventory!.Renditions)
                {
                    await using var file = File.OpenRead(Path.Combine(scratch,
                        ProcessedMediaVerifier.FileName(rendition.Name, media.SourceFormat.IsSvg())));
                    await storage.UploadAsync(storage.ReleaseBucket,
                        WorkMediaKeys.Rendition(media.Id, rendition.Name, media.SourceFormat.IsSvg()), file,
                        rendition.Name == "full" ? media.SourceFormat.ContentType() : "image/webp", ct);
                }
                await CommitAsync(pipeline, media.Id, processed.Inventory, limit, async () =>
                {
                    foreach (var rendition in processed.Inventory.Renditions)
                        await storage.DeleteAsync(storage.ReleaseBucket,
                            WorkMediaKeys.Rendition(media.Id, rendition.Name, media.SourceFormat.IsSvg()), ct);
                }, clock.GetUtcNow(), ct);
            }
        }
        catch (InvalidDataException error)
        {
            logger.LogWarning(error, "Work media {MediaId} produced an invalid output", media.Id);
            await pipeline.MarkFailedAsync(media.Id, PackageRejections.ProcessingFailed, clock.GetUtcNow(), ct);
        }
        finally
        {
            if (File.Exists(tarPath)) File.Delete(tarPath);
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        await FinishAsync(media.Id, name, ct);
        return true;
    }

    /// <summary>
    /// Stops the Jobs of images that were deleted or replaced meanwhile. Such a Job would hold one of the few places until it
    /// expires, and one person who changes their mind a few times would keep everybody waiting.
    /// </summary>
    public async Task StopDeletedAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var pipeline = new WorkMediaPipeline(scope.ServiceProvider.GetRequiredService<AyrportDbContext>(),
            scope.ServiceProvider.GetService<FoundingCatalogOptions>());
        foreach (var id in await pipeline.ListDeletedInProcessingAsync(ct))
        {
            try
            {
                await jobs.DeleteAsync(ProcessorJobs.MediaName(id), ct);
                await pipeline.StoppedAsync(id, clock.GetUtcNow(), ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(error, "Could not stop the processing of deleted media {MediaId}", id);
            }
        }
    }

    // Retry once a minute if the worker stopped after recording the final status
    // but before deleting the temporary upload objects. Never touch renditions.
    public async Task SweepArtifactsAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var before = clock.GetUtcNow().AddMinutes(-10);
        var ids = await db.WorkMedia.AsNoTracking().Where(m => m.ArtifactsDeletedAt == null &&
                m.ProcessedAt < before && (m.Status == WorkMediaStatus.Ready || m.Status == WorkMediaStatus.Failed))
            .OrderBy(m => m.ProcessedAt).Take(50).Select(m => m.Id).ToListAsync(ct);
        foreach (var id in ids)
        {
            try { await FinishAsync(id, ProcessorJobs.MediaName(id), ct); }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(error, "Could not finish media cleanup for {MediaId}", id);
            }
        }
    }

    private async Task FinishAsync(Guid mediaId, string jobName, CancellationToken ct)
    {
        await storage.DeleteAsync(storage.UploadBucket, WorkMediaKeys.Source(mediaId), ct);
        await storage.DeleteAsync(storage.UploadBucket, WorkMediaKeys.Output(mediaId), ct);
        await jobs.DeleteAsync(jobName, ct);
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        await db.WorkMedia.Where(m => m.Id == mediaId && m.ArtifactsDeletedAt == null &&
                (m.Status == WorkMediaStatus.Ready || m.Status == WorkMediaStatus.Failed))
            .ExecuteUpdateAsync(update => update.SetProperty(m => m.ArtifactsDeletedAt, clock.GetUtcNow()), ct);
    }
}

/// <summary>Extracts a media Job's flat TAR: only regular files with the names a media output may have.</summary>
public static class MediaArtifactExtractor
{
    private static readonly HashSet<string> Names =
    [
        .. from rendition in MediaRenditions.Gallery from svg in new[] { false, true } select ProcessedMediaVerifier.FileName(rendition.Name, svg),
        ProcessedMediaVerifier.InventoryFile, ProcessedMediaVerifier.RejectionFile
    ];

    public static async Task ExtractAsync(string tarPath, string target, CancellationToken ct = default)
    {
        try { await ExtractEntriesAsync(tarPath, target, ct); }
        catch (Exception error) when (ProcessorOutput.IsMalformedTar(error))
        {
            throw new InvalidDataException("The media output TAR is malformed.", error);
        }
    }

    private static async Task ExtractEntriesAsync(string tarPath, string target, CancellationToken ct)
    {
        await using var source = File.OpenRead(tarPath);
        using var tar = new TarReader(source);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (await tar.GetNextEntryAsync(cancellationToken: ct) is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                !Names.Contains(entry.Name) || !seen.Add(entry.Name) || entry.DataStream is null ||
                entry.Length is < 0 or > WorkMediaLimits.MaxRenditionBytes)
                throw new InvalidDataException("The media output TAR is invalid.");
            await using var output = new FileStream(Path.Combine(target, entry.Name), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
            await entry.DataStream.CopyToAsync(output, ct);
            if (output.Length != entry.Length)
                throw new InvalidDataException("The media output TAR has a truncated file.");
        }
    }
}

/// <summary>Removes tombstoned media: its files from storage first, then its rows.</summary>
public sealed class WorkMediaCleanup(IServiceScopeFactory scopes, IWorkMediaStorage storage, TimeProvider clock,
    ILogger<WorkMediaCleanup> logger)
{
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        return await SweepAsync(scope.ServiceProvider.GetRequiredService<AyrportDbContext>(), ct);
    }

    internal async Task<int> SweepAsync(AyrportDbContext db, CancellationToken ct)
    {
        var pipeline = new WorkMediaPipeline(db);
        var purged = 0;
        await pipeline.DropOrphansAsync(clock.GetUtcNow(), ct);
        await pipeline.RemoveUnusedCoversAsync(clock.GetUtcNow(), ct);
        foreach (var mediaId in await pipeline.ListTombstonesAsync(20, clock.GetUtcNow(), ct))
        {
            try
            {
                await storage.DeleteAsync(mediaId, ct);
                await pipeline.PurgeAsync(mediaId, ct);
                purged++;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Work media {MediaId} awaits cleanup retry", mediaId);
            }
        }
        return purged;
    }
}

/// <summary>Runs <see cref="WorkMediaCleanup"/> and <see cref="DraftFileCleanup"/> every minute.</summary>
public sealed class MediaCleanupWorker(WorkMediaCleanup cleanup, DraftFileCleanup drafts, ILogger<MediaCleanupWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await cleanup.SweepAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Game media cleanup failed"); }
            try { await drafts.SweepAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Draft file cleanup failed"); }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
