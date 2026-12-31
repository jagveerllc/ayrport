using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Storage;

/// <summary>
/// The processing worker's package pipeline: one restricted processor Job per upload with two signed URLs, then the
/// processor's TAR verified again in trusted code, its files copied to the release bucket and the release committed.
/// The Job is deleted as soon as the upload's result is recorded (ready, or failed for any reason), so finished Jobs
/// don't hold the processor namespace's Job quota; a transient failure keeps it, so the output can be collected on
/// the next pass, until the upload has been processed for <see cref="MaxProcessingTime"/>. Then the upload's source ZIP and processor output leave the upload bucket: a release keeps its
/// validated files in the release bucket, and a refused package has nothing worth keeping. A delete that fails is
/// retried by <see cref="SweepArtifactsAsync"/>. Every status change is conditional on the status read
/// (<see cref="UploadTransitions"/>): an upload the retention policy expired meanwhile stays expired, and the files
/// copied for it are deleted.
/// </summary>
public sealed class HostedPackageProcessing(
    IServiceScopeFactory scopes, ProcessorJobs jobs, IProcessingStorage storage, TimeProvider clock,
    ILogger<HostedPackageProcessing> logger)
{
    /// <summary>An upload that still fails this long after its processing started ends as failed.</summary>
    public static readonly TimeSpan MaxProcessingTime = TimeSpan.FromHours(1);

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    /// <summary>False when every place for a Job is taken, so the upload waits.</summary>
    public async Task<bool> ProcessOneAsync(Guid uploadId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var committer = ReleaseCommitter.For(scope.ServiceProvider, clock, logger);
        var upload = await db.WorkUploads.AsNoTracking().SingleOrDefaultAsync(u => u.Id == uploadId &&
            (u.Status == WorkUploadStatus.Pending || u.Status == WorkUploadStatus.Processing), ct);
        if (upload is null) return true;
        if (upload.Status == WorkUploadStatus.Pending && !await UploadTransitions.StartAsync(db, upload.Id,
                WorkUploadStatus.Pending, upload.StartedAt, clock.GetUtcNow(), ct))
            return true;
        try { return await AttemptAsync(db, committer, upload, ct); }
        catch (Exception error) when (!ct.IsCancellationRequested &&
            upload.StartedAt < clock.GetUtcNow() - MaxProcessingTime)
        {
            logger.LogError(error, "Upload {UploadId} still fails after {Time}", upload.Id, MaxProcessingTime);
            await committer.FailAsync(upload.Id, PackageRejections.ProcessingFailed, ct);
            await CleanUpAsync(upload.Id, ct);
            return true;
        }
    }

    private async Task<bool> AttemptAsync(AyrportDbContext db, ReleaseCommitter committer, WorkUploadRecord upload,
        CancellationToken ct)
    {
        var state = await jobs.GetAsync(upload.Id, ct);
        if (state == ProcessorJobState.Missing)
        {
            var source = await storage.SignReadAsync(storage.UploadBucket,
                GcsWorkStorage.SourceKey(upload.Id), TimeSpan.FromMinutes(30), ct);
            var output = await storage.SignWriteAsync(storage.UploadBucket,
                GcsWorkStorage.OutputKey(upload.Id), TimeSpan.FromMinutes(30), ct);
            // Waiting for a place isn't processing time.
            if (await jobs.CreateAsync(upload.Id, source, output, ct)) return true;
            await UploadTransitions.RequeueAsync(db, upload.Id, ct);
            return false;
        }
        if (state == ProcessorJobState.Running) return true;
        if (state == ProcessorJobState.Failed)
        {
            await committer.FailAsync(upload.Id, PackageRejections.ProcessingFailed, ct);
            await CleanUpAsync(upload.Id, ct);
            return true;
        }

        var scratch = Path.Combine(Path.GetTempPath(), "ayrport-" + upload.Id.ToString("N"));
        var tarPath = scratch + ".tar";
        var workerToken = ct;
        try
        {
            Directory.CreateDirectory(scratch);
            await using (var output = new BoundedFileWriteStream(
                new FileStream(tarPath, FileMode.Create, FileAccess.Write,
                    FileShare.None, 64 * 1024, FileOptions.Asynchronous),
                600L * 1024 * 1024))
                await storage.DownloadAsync(storage.UploadBucket,
                    GcsWorkStorage.OutputKey(upload.Id), output, ct);
            await HostedArtifactExtractor.ExtractAsync(tarPath, scratch, ct);
            var package = await ProcessedOutputVerifier.VerifyAsync(scratch,
                upload.ArchiveSha256, ct);
            package.Declarations.RequireArtifact();
            await committer.RequireTitleAsync(upload, ct);
            // A cheap check before copying anything; the commit checks again under the quota lock.
            await RetainedStorageQuota.EnsureFitsAsync(db, upload.WorkspaceId, package.TotalBytes,
                (await committer.RightsAsync(upload, ct)).RetainedLimitMb, ct);
            await using var lease = await ProcessingLease.TryTakeAsync(db, $"release:{upload.Id:N}", ct);
            if (lease is null) return true;
            ct = lease.Token;
            // Record ownership before any copies. A crash must leave the prefixes discoverable even
            // when retirement or retention ends this upload before its next processing attempt.
            if (await db.WorkUploads.Where(u => u.Id == upload.Id && u.Status == WorkUploadStatus.Processing)
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.ReleaseCopiesPending, true), ct) != 1)
                return true;
            await Parallel.ForEachAsync(package.Files,
                new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct },
                async (file, token) =>
                {
                    var path = Path.Combine(scratch, file.Path.Replace('/', Path.DirectorySeparatorChar));
                    await using var input = File.OpenRead(path);
                    if (!ContentTypes.TryGetContentType(file.Path, out var contentType))
                        contentType = "application/octet-stream";
                    await storage.UploadAsync(storage.ReleaseBucket,
                        GcsWorkStorage.ReleaseKey(upload.Id, file.Path), input, contentType, token);
                });
            // Brotli copies of the verified files (ReleaseEncodings), beside them in the release bucket.
            var brotli = await ReleaseEncodings.EncodeAsync(scratch, package.Files, scratch + ".encoding",
                async (file, temporary, token) =>
                {
                    await using var input = File.OpenRead(temporary);
                    if (!ContentTypes.TryGetContentType(file.Path, out var contentType))
                        contentType = "application/octet-stream";
                    await storage.UploadAsync(storage.ReleaseBucket,
                        ReleaseEncodings.ObjectKey(upload.Id, file.Path), input, contentType, token);
                }, ct);
            var rights = await committer.RightsAsync(upload, ct);
            await using var commit = await db.Database.BeginTransactionAsync(ct);
            if (!await lease.StillHeldAsync(ct)) return true;
            // CommitAsync checks the upload status atomically. An expired upload follows the
            // refusal path below so its copies, processor job and temporary objects are removed.
            await committer.CommitAsync(upload, package, brotli, $"releases/{upload.Id:N}", rights, ct);
            await db.WorkUploads.Where(u => u.Id == upload.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.ReleaseCopiesPending, false), ct);
            await commit.CommitAsync(ct);
            logger.LogInformation("Validated hosted upload {UploadId} for work {WorkId}", upload.Id, upload.WorkId);
        }
        catch (Exception error)
        {
            // Anything that isn't the package's fault is tried again on the next pass.
            if (!await committer.RefuseAsync(upload.Id, error, workerToken)) throw;
        }
        finally
        {
            if (File.Exists(tarPath)) File.Delete(tarPath);
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
            if (Directory.Exists(scratch + ".encoding")) Directory.Delete(scratch + ".encoding", recursive: true);
        }
        // Reached only once the result is recorded; any other failure leaves the upload Processing and its Job in
        // place (and its source and output in the bucket) for the next pass.
        await CleanUpAsync(upload.Id, workerToken);
        return true;
    }

    private async Task CleanUpAsync(Guid uploadId, CancellationToken ct)
    {
        await RecoverCopiesAsync(uploadId, ct);
        await DeleteJobAsync(ProcessorJobs.Name(uploadId), ct);
        await DeleteArtifactsAsync(uploadId, ct);
    }

    /// <summary>
    /// Removes the bucket objects of uploads whose result was recorded at least five minutes ago but whose objects
    /// may still be there: a delete that failed. Returns how many uploads it cleaned.
    /// </summary>
    public async Task<int> SweepArtifactsAsync(CancellationToken ct)
    {
        List<Guid> due;
        List<Guid> abandoned;
        using (var scope = scopes.CreateScope())
        {
            var cutoff = clock.GetUtcNow() - TimeSpan.FromMinutes(5);
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            abandoned = await AbandonedCopies(db).OrderBy(u => u.FinishedAt).Take(50)
                .Select(u => u.Id).ToListAsync(ct);
            due = await db.WorkUploads.AsNoTracking()
                .Where(u => u.ArtifactsDeletedAt == null && u.FinishedAt != null && u.FinishedAt < cutoff &&
                    (u.Status == WorkUploadStatus.Ready || u.Status == WorkUploadStatus.Failed))
                .OrderBy(u => u.FinishedAt).Take(50).Select(u => u.Id).ToListAsync(ct);
        }
        foreach (var id in abandoned)
            await RecoverCopiesAsync(id, ct);
        var cleaned = 0;
        foreach (var uploadId in due)
            if (await DeleteArtifactsAsync(uploadId, ct))
                cleaned++;
        if (cleaned > 0)
            logger.LogInformation("Removed the source and output of {Count} processed uploads from the upload bucket",
                cleaned);
        return cleaned;
    }

    // Failed is terminal. Never remove a prefix with a committed release, even if a stale
    // marker survives a rolling upgrade. The caller rechecks after acquiring the lease.
    private static IQueryable<WorkUploadRecord> AbandonedCopies(AyrportDbContext db) =>
        db.WorkUploads.Where(u => u.ReleaseCopiesPending && u.Status == WorkUploadStatus.Failed &&
            u.ReleaseId == null && !db.WorkReleases.Any(r => r.Id == u.Id));

    private async Task RecoverCopiesAsync(Guid uploadId, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            await using var lease = await ProcessingLease.TryTakeAsync(db, $"release:{uploadId:N}", ct);
            if (lease is null) return;
            ct = lease.Token;
            if (!await AbandonedCopies(db).AnyAsync(u => u.Id == uploadId, ct)) return;
            await storage.DeleteUnclaimedCopiesAsync(uploadId, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (!await lease.StillHeldAsync(ct)) return;
            await AbandonedCopies(db).Where(u => u.Id == uploadId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.ReleaseCopiesPending, false), ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Unclaimed release copies of {UploadId} stay until the next sweep", uploadId);
        }
    }

    /// <summary>
    /// Deletes an upload's source ZIP and processor output (deleting a missing object succeeds) and records it. A
    /// failure is logged and left to <see cref="SweepArtifactsAsync"/>: the result is already recorded.
    /// </summary>
    private async Task<bool> DeleteArtifactsAsync(Guid uploadId, CancellationToken ct)
    {
        try
        {
            await storage.DeleteAsync(storage.UploadBucket, GcsWorkStorage.SourceKey(uploadId), ct);
            await storage.DeleteAsync(storage.UploadBucket, GcsWorkStorage.OutputKey(uploadId), ct);
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().WorkUploads
                .Where(u => u.Id == uploadId && u.ArtifactsDeletedAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.ArtifactsDeletedAt, clock.GetUtcNow()), ct);
            return true;
        }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "The bucket objects of upload {UploadId} stay until the next sweep", uploadId);
            return false;
        }
    }

    /// <summary>
    /// Deletes a finished Job whose result is recorded. A failure here costs nothing but quota until the Job's TTL
    /// (<see cref="ProcessorJobs.FinishedJobTtlSeconds"/>) removes it, so it is logged rather than thrown.
    /// </summary>
    private async Task DeleteJobAsync(string job, CancellationToken ct)
    {
        try { await jobs.DeleteAsync(job, ct); }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Processor Job {Job} stays until its TTL", job);
        }
    }
}
