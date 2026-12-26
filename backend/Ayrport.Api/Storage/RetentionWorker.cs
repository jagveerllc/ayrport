using Jagveer.Platform.Contracts.Problems;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Ayrport.Application.Retention;
using Ayrport.Application.Workspaces;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.Storage;

/// <summary>What one retention pass did; <see cref="Ran"/> is false when another replica's pass was running.</summary>
public sealed record RetentionPass(
    bool Ran, bool StandingsChecked, int LapsedReleases, int HiddenReleases, int InactiveReleases, int ExpiredUploads,
    int ExpiredImages, int DeletedReleases, int DeletedFiles, long DeletedBytes, int DeletedImages)
{
    public static readonly RetentionPass Skipped = new(false, false, 0, 0, 0, 0, 0, 0, 0, 0, 0);
}

/// <summary>
/// One pass of the retention policy, on one replica at a time (a PostgreSQL advisory lock):
/// <list type="number">
/// <item>Records when each period was first set, and keeps releases' inactive-since times right.</item>
/// <item>Records when each workspace's publishing right ended, as Accounts says.</item>
/// <item>For each category with a period: what is due (a full period after the later of entering the state and the
/// period being set) is marked for removal: releases invalidated, stale uploads failed. A lapsed workspace's builds go
/// only when this pass confirmed its right is still ended.</item>
/// <item>The cleanup then deletes what was marked from storage, and after that its file and rendition rows.</item>
/// </list>
/// Every step is idempotent. One log line per pass carries its counts.
/// </summary>
public sealed class RetentionSweep(
    IServiceScopeFactory scopes, IOptions<RetentionOptions> retention, IOptions<StorageOptions> storage,
    IHostEnvironment environment, TimeProvider clock,
    ILogger<RetentionSweep> logger)
{
    private const string LockKey = "ayrport:retention";

    public async Task<RetentionPass> RunAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        // A session lock on a connection held for the pass: other replicas skip rather than repeat the work.
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await db.Database.SqlQuery<bool>(
                    $"SELECT pg_try_advisory_lock(hashtextextended({LockKey}, 0)) AS \"Value\"").SingleAsync(ct))
                return RetentionPass.Skipped;
            try { return await PassAsync(scope.ServiceProvider, db, ct); }
            finally
            {
                await db.Database.ExecuteSqlAsync(
                    $"SELECT pg_advisory_unlock(hashtextextended({LockKey}, 0))", CancellationToken.None);
            }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private async Task<RetentionPass> PassAsync(IServiceProvider services, AyrportDbContext db, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var options = retention.Value;
        var now = clock.GetUtcNow();
        var repository = new RetentionRepository(db);
        var policySince = await repository.SyncPoliciesAsync(options, now, ct);
        await repository.TrackInactiveReleasesAsync(now, ct);

        var standingsChecked = false;
        var ended = new List<string>();
        var standings = services.GetRequiredService<IWorkspaceStandings>();
        try
        {
            foreach (var batch in (await repository.WorkspacesWithGamesAsync(ct)).Chunk(100))
            {
                var current = await standings.GetStandingsAsync(batch, now, ct);
                ended.AddRange(current.Where(s => s.Value.Ended).Select(s => s.Key));
                await repository.RecordStandingsAsync(current, now, ct);
            }
            standingsChecked = true;
        }
        catch (AccountsUnavailableException error)
        {
            // Fail closed: nothing is removed for a workspace whose standing wasn't confirmed now.
            logger.LogWarning(error, "Retention couldn't check every workspace with the control plane");
        }

        var lapsed = 0;
        if (Cutoff(RetentionCategory.LapsedPublishing) is { } lapsedCutoff && ended.Count > 0)
        {
            var due = (await repository.PublishingLostAsync(ended, ct))
                .Where(entry => entry.Value <= lapsedCutoff).Select(entry => entry.Key).ToList();
            if (due.Count > 0)
                lapsed = await repository.RemoveBuildsAsync(await repository.GamesWithBuildsAsync(due, ct), now, ct);
        }
        var hidden = Cutoff(RetentionCategory.HiddenGames) is { } hiddenCutoff
            ? await repository.RemoveHiddenBuildsAsync(await repository.HiddenGamesDueAsync(hiddenCutoff, ct),
                now, ct)
            : 0;
        var inactive = Cutoff(RetentionCategory.InactiveReleases) is { } inactiveCutoff
            ? await repository.RemoveInactiveReleasesAsync(inactiveCutoff, ct)
            : 0;
        var expiredUploads = 0;
        var expiredImages = 0;
        // Part IDs expire independently of the deployment's policy on recorded uploads.
        if (storage.Value.Mode == StorageMode.Gcs && services.GetService<GcsGameStorage>() is { } bucket)
        {
            try { await bucket.DeleteUntrackedUploadsAsync(db, now.AddHours(-2), ct, partsOnly: true); }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Temporary upload parts will be checked again next pass");
            }
        }
        if (Cutoff(RetentionCategory.OrphanedUploads) is { } uploadCutoff)
        {
            var expired = await repository.ExpireUploadsAsync(uploadCutoff, now, ct);
            expiredUploads = expired.Count;
            foreach (var uploadId in expired)
                await DeleteUploadFilesAsync(services, db, repository, uploadId, now, ct);
            expiredImages = await repository.ExpireMediaUploadsAsync(uploadCutoff, now, ct);
            if (storage.Value.Mode == StorageMode.Gcs && services.GetService<GcsGameStorage>() is { } gcs)
            {
                try { await gcs.DeleteUntrackedUploadsAsync(db, uploadCutoff, ct); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    logger.LogWarning(error, "Untracked temporary uploads will be checked again next pass");
                }
            }
        }

        // Reuse the scope holding the lock. Opening a second connection here
        // would starve a single-slot pool until the command times out.
        // Storage first, rows after: the same cleanup that finishes an editor's deletions.
        var deleted = new ReleaseCleanupResult(0, 0, 0);
        var images = 0;
        if (services.GetService<ReleaseFileCleanup>() is { } releaseCleanup)
            for (var round = 0; round < 100; round++)
            {
                var sweep = await releaseCleanup.SweepAsync(services, ct);
                if (sweep.Releases == 0) break;
                deleted = new(deleted.Releases + sweep.Releases, deleted.Files + sweep.Files,
                    deleted.Bytes + sweep.Bytes);
            }
        if (services.GetService<GameMediaCleanup>() is { } mediaCleanup)
            for (var round = 0; round < 100; round++)
            {
                var purged = await mediaCleanup.SweepAsync(db, ct);
                if (purged == 0) break;
                images += purged;
            }

        var pass = new RetentionPass(true, standingsChecked, lapsed, hidden, inactive, expiredUploads, expiredImages, deleted.Releases, deleted.Files, deleted.Bytes, images);
        logger.LogInformation(
            "Retention pass in {ElapsedMs} ms: standings checked {StandingsChecked}; marked releases: " +
            "{LapsedReleases} of lapsed workspaces, {HiddenReleases} of hidden games, {InactiveReleases} inactive; " +
            "expired {ExpiredUploads} uploads and {ExpiredImages} image uploads; deleted {DeletedReleases} releases " +
            "({DeletedFiles} files, {DeletedBytes} bytes) and {DeletedImages} images",
            watch.ElapsedMilliseconds, pass.StandingsChecked, pass.LapsedReleases, pass.HiddenReleases,
            pass.InactiveReleases, pass.ExpiredUploads, pass.ExpiredImages, pass.DeletedReleases, pass.DeletedFiles,
            pass.DeletedBytes,
            pass.DeletedImages);
        return pass;

        // Items that entered their state at or before this time are due: a period after it, and the policy itself
        // set at least a period ago. Null when the category is kept, or nothing can be due yet.
        DateTimeOffset? Cutoff(RetentionCategory category) =>
            options.Days(category) is { } days && policySince.TryGetValue(category, out var since) &&
            since <= now.AddDays(-days)
                ? now.AddDays(-days)
                : null;
    }

    /// <summary>An expired upload's source and processor output (or local files), wherever storage keeps them.</summary>
    private async Task DeleteUploadFilesAsync(IServiceProvider services, AyrportDbContext db,
        RetentionRepository repository, Guid uploadId, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            if (storage.Value.Mode == StorageMode.Gcs)
            {
                var gcs = services.GetRequiredService<IProcessingStorage>();
                await gcs.DeleteAsync(gcs.UploadBucket, GcsGameStorage.SourceKey(uploadId), ct);
                await gcs.DeleteAsync(gcs.UploadBucket, GcsGameStorage.OutputKey(uploadId), ct);
            }
            else if (storage.Value.Mode == StorageMode.Local && environment.IsDevelopment())
            {
                var paths = services.GetRequiredService<StoragePaths>();
                File.Delete(paths.Upload(uploadId));
                foreach (var directory in new[] { paths.Staging(uploadId), paths.Release(uploadId),
                             paths.Encoded(uploadId) })
                    // A release directory without a release row is leftover processor output.
                    if (Directory.Exists(directory) && (directory == paths.Staging(uploadId) ||
                            !await db.GameReleases.AnyAsync(r => r.Id == uploadId, ct)))
                        Directory.Delete(directory, recursive: true);
            }
            else return;
            await repository.MarkUploadArtifactsDeletedAsync(uploadId, now, ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "The files of expired upload {UploadId} stay until the next pass", uploadId);
        }
    }
}

/// <summary>Runs <see cref="RetentionSweep"/> every hour, the first time a minute after startup.</summary>
public sealed class RetentionWorker(RetentionSweep sweep, ILogger<RetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); }
        catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await sweep.RunAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError(error, "Retention pass failed"); }
            await Task.Delay(TimeSpan.FromHours(1), stoppingToken);
        }
    }
}
