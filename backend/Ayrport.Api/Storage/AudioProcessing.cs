using System.Globalization;
using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ayrport.Api.Storage;

/// <summary>One restricted Job per recording, started and collected by <see cref="HostedProcessingWorker"/>. Local
/// development uses the same isolated command with credentials removed. A pending upload never changes a live edition.</summary>
public sealed class AudioProcessing(IServiceScopeFactory scopes, AudioStorage storage, IOptions<ProcessingOptions> options,
    IHostEnvironment environment, TimeProvider clock, ILogger<AudioProcessing> logger) : BackgroundService
{
    private static string JobName(Guid id) => $"ayrport-audio-{id:N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextSweep = DateTimeOffset.MinValue;
        var local = !options.Value.WorkerEnabled;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
                var now = clock.GetUtcNow();
                if (now >= nextSweep)
                {
                    nextSweep = now.AddMinutes(1);
                    await SweepAsync(db, now, stoppingToken);
                }
                foreach (var id in await db.AudioAssets.Where(a => local && (a.Status == "Pending" || a.Status == "Processing"))
                    .OrderBy(a => a.CreatedAt).Take(16).Select(a => a.Id).ToListAsync(stoppingToken))
                {
                    try { await ProcessAsync(id, stoppingToken); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                    catch (Exception ex)
                    {
                        // Signed URLs and request bodies must stay out of logs. Transient failures retry.
                        logger.LogWarning("Audio {AudioId} awaiting retry ({ErrorType})", id, ex.GetType().Name);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogError("Audio worker failed ({ErrorType})", error.GetType().Name); }
            await Task.Delay(local ? TimeSpan.FromSeconds(3) : TimeSpan.FromMinutes(1), stoppingToken);
        }
    }

    /// <summary>False when every place for a Job is taken, so the recording waits.</summary>
    public async Task<bool> ProcessAsync(Guid id, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        await using var lease = await ProcessingLease.TryTakeAsync(db, $"audio:{id:N}", ct);
        if (lease is null) return true;
        ct = lease.Token;
        var audio = await db.AudioAssets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.CompletedAt == null, ct);
        if (audio is null || audio.Status is not ("Pending" or "Processing")) return true;
        var now = clock.GetUtcNow();
        if (audio.StartedAt is null)
        {
            if (await db.AudioAssets.Where(a => a.Id == id && a.Status == "Pending")
                .ExecuteUpdateAsync(q => q.SetProperty(a => a.StartedAt, now).SetProperty(a => a.Status, "Processing"), ct) == 0)
                return true;
        }
        var scratch = Directory.CreateTempSubdirectory("ayrport-audio-");
        try
        {
            if (audio.StartedAt < now.AddMinutes(-30)) throw new GivenUpException("Audio job expired.");
            string[] selection = audio.ClipStartSeconds is { } start && audio.ClipDurationSeconds is { } duration
                ? [start.ToString(CultureInfo.InvariantCulture), duration.ToString(CultureInfo.InvariantCulture)] : [];
            var target = Path.Combine(scratch.FullName, "processed");
            if (options.Value.WorkerEnabled)
            {
                var jobs = scope.ServiceProvider.GetRequiredService<ProcessorJobs>();
                var job = JobName(id);
                switch (await jobs.GetAsync(job, ct))
                {
                    case ProcessorJobState.Missing:
                        // Waiting for a place isn't processing time, so it doesn't count toward the 30 minutes.
                        if (await jobs.CreateAsync(job, ["--audio-remote", audio.Format,
                            await storage.SignInputAsync(id, ct), await storage.SignOutputAsync(id, ct), .. selection], ct))
                            return true;
                        await db.AudioAssets.Where(a => a.Id == id && a.Status == "Processing")
                            .ExecuteUpdateAsync(q => q.SetProperty(a => a.StartedAt, (DateTimeOffset?)null)
                                .SetProperty(a => a.Status, "Pending"), ct);
                        return false;
                    case ProcessorJobState.Running: return true;
                    case ProcessorJobState.Failed: throw new InvalidDataException("Processor rejected the track.");
                }
                await using var output = new BoundedFileWriteStream(File.Create(target), AudioArtifact.MaxOutputBytes);
                await storage.DownloadOutputAsync(id, output, ct);
            }
            else
            {
                await LocalProcessor.RunAsync(LocalProcessor.Resolve(options.Value, environment),
                    ["--audio", audio.Format, storage.FilePath(id, "source"), target, .. selection], scratch.FullName,
                    TimeSpan.FromMinutes(5), ct);
            }
            var verified = await AudioArtifact.ReadAsync(target, ct, audio.ClipStartSeconds, audio.ClipDurationSeconds);
            var workspace = await db.Games.Where(g => g.Id == audio.GameId && g.Kind == PublicationKinds.Track &&
                g.RetiredAt == null && g.HiddenAt == null).Select(g => g.WorkspaceId).SingleOrDefaultAsync(ct);
            if (workspace is null) throw new GivenUpException("Track unavailable.");
            var grant = await scope.ServiceProvider.GetRequiredService<IWorkspaceEntitlements>().GetAsync(workspace, ct);
            if (grant?.WorkspaceId != workspace || !grant.IsActiveAt(clock.GetUtcNow()))
                throw new GivenUpException("Publisher unavailable.");
            // A processing row owns both output keys until it is ready or failed. Its lease also keeps
            // a concurrent takedown sweep from finishing cleanup while these writes are in flight.
            var total = verified.Mp3.Length + (verified.Clip?.Length ?? 0);
            await RetainedStorageQuota.EnsureFitsAsync(db, workspace, total, grant.Limit("retained_bytes_mb"), ct);
            await storage.SaveTrackAsync(id, verified.Mp3, ct);
            if (verified.Clip is { } clip && audio.ClipAudioId is { } clipId)
                await storage.SaveTrackAsync(clipId, clip, ct);

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (!await lease.StillHeldAsync(ct)) return true;
            await WorkspaceQuotaLock.AcquireAsync(db, workspace, ct);
            audio = await db.AudioAssets.FromSqlInterpolated(
                $"SELECT * FROM \"AudioAssets\" WHERE \"Id\" = {id} FOR UPDATE").SingleOrDefaultAsync(ct);
            if (audio is not { Status: "Processing" }) return true;
            await RetainedStorageQuota.EnsureFitsAsync(db, workspace, total, grant.Limit("retained_bytes_mb"), ct);
            audio.ClipBytes = verified.Clip?.Length ?? 0;
            audio.Status = "Ready";
            audio.Bytes = verified.Mp3.Length;
            audio.DurationSeconds = verified.DurationSeconds;
            audio.Waveform = verified.Waveform;
            audio.CompletedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (Exception ex) when (ErrorCode(ex) is not null)
        {
            var code = ErrorCode(ex);
            await db.AudioAssets.Where(a => a.Id == id && a.Status == "Processing").ExecuteUpdateAsync(q => q
                .SetProperty(a => a.Status, "Failed").SetProperty(a => a.ErrorCode, code).SetProperty(a => a.CompletedAt, now), ct);
        }
        finally { scratch.Delete(recursive: true); }
        await FinishAsync(db, id, ct);
        return true;
    }

    /// <summary>Null for a passing fault, which is tried again. The processor says only that it failed, which a file does it can't read.</summary>
    private static string? ErrorCode(Exception error) => error switch
    {
        InvalidDataException or LocalProcessorFailedException => TrackErrors.Invalid,
        RetainedQuotaExceededException => TrackErrors.Quota,
        GivenUpException => TrackErrors.Failed,
        _ => null
    };

    private sealed class GivenUpException(string message) : Exception(message);

    private async Task FinishAsync(AyrportDbContext db, Guid id, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        if (options.Value.WorkerEnabled)
            await scope.ServiceProvider.GetRequiredService<ProcessorJobs>().DeleteAsync(JobName(id), ct);
        await storage.DeleteTemporaryAsync(id, ct);
        if (await db.AudioAssets.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.Status == "Failed", ct)
            is { } failed)
        {
            await storage.DeleteTrackAsync(id, ct);
            if (failed.ClipAudioId is { } clipId) await storage.DeleteTrackAsync(clipId, ct);
        }
        await db.AudioAssets.Where(a => a.Id == id && a.CompletedAt != null)
            .ExecuteUpdateAsync(q => q.SetProperty(a => a.CleanedAt, clock.GetUtcNow()), ct);
    }

    public async Task SweepAsync(AyrportDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        await db.AudioAssets.Where(a => a.Status == "Uploading" && a.CreatedAt < now.AddHours(-1))
            .ExecuteUpdateAsync(q => q.SetProperty(a => a.Status, "Failed").SetProperty(a => a.ErrorCode, TrackErrors.Failed)
                .SetProperty(a => a.CompletedAt, now), ct);
        foreach (var id in await db.AudioAssets.Where(a => a.CompletedAt != null && a.CleanedAt == null)
            .Select(a => a.Id).Take(32).ToArrayAsync(ct))
        {
            await using var lease = await ProcessingLease.TryTakeAsync(db, $"audio:{id:N}", ct);
            if (lease is not null) await FinishAsync(db, id, lease.Token);
        }
        await ProcessingLease.PruneAsync(db, ct);
        // Wait a day for Studio to attach a new track or sample, unless its title is gone. A draft keeps it, and any retained
        // release, even an inactive one.
        // The publication editor holds the same quota lock while resolving references.
        var orphans = await (from a in db.AudioAssets
                             join g in db.Games on a.GameId equals g.Id
                             where a.CleanedAt != null && (a.CompletedAt < now.AddDays(-1) || g.RetiredAt != null) &&
                                 !db.GameReleases.Any(r => r.GameId == a.GameId && r.IsValidated &&
                                     r.NativeJson != null && r.NativeJson.Contains(a.Id.ToString())) &&
                                 !db.WorkDrafts.Any(d => d.GameId == a.GameId && d.Content.Contains(a.Id.ToString()))
                             select new { a.Id, g.WorkspaceId, a.GameId, a.ClipAudioId }).Take(32).ToArrayAsync(ct);
        foreach (var row in orphans)
        {
            await using var lease = await ProcessingLease.TryTakeAsync(db, $"audio:{row.Id:N}", ct);
            if (lease is null) continue;
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                await WorkspaceQuotaLock.AcquireAsync(db, row.WorkspaceId, ct);
                if (await db.GameReleases.AnyAsync(r => r.GameId == row.GameId && r.IsValidated &&
                    r.NativeJson != null && r.NativeJson.Contains(row.Id.ToString()), ct) ||
                    await db.WorkDrafts.AnyAsync(d => d.GameId == row.GameId && d.Content.Contains(row.Id.ToString()), ct)) continue;
                // No edition may attach it once marked. A crash leaves both keys for the next sweep.
                if (await db.AudioAssets.Where(a => a.Id == row.Id && a.CleanedAt != null)
                        .ExecuteUpdateAsync(q => q.SetProperty(a => a.Status, "Deleting"), ct) != 1) continue;
                await transaction.CommitAsync(ct);
            }
            await storage.DeleteTrackAsync(row.Id, lease.Token);
            if (row.ClipAudioId is { } clipId) await storage.DeleteTrackAsync(clipId, lease.Token);
            await db.AudioAssets.Where(a => a.Id == row.Id && a.Status == "Deleting").ExecuteDeleteAsync(lease.Token);
        }
    }
}
