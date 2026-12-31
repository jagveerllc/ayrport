using System.Security.Cryptography;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.MediaJobs;

/// <summary>
/// Runs in the trusted API. A lease can be reclaimed before disclosure or during verification. Once a
/// provider may have received anything, a lost receipt means reconciliation, never a second dispatch.
/// Each transition locks a fresh row and verifies the lease so cancellation and erasure win over late work.
/// </summary>
internal sealed class MediaJobRunner(AyrportDbContext db, MediaJobAccess access, MediaBudget budget,
    IMediaGateway gateway)
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    public async Task<bool> ProcessNextAsync(CancellationToken ct)
    {
        if (await ClaimAsync(ct) is not { } job) return false;
        if (job.State == "running" && !job.Dispatched)
        {
            if (await DispatchAsync(job, ct) is not { } order) return true;
            MediaReceipt? receipt = null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                var response = await gateway.SendAsync(order, timeout.Token);
                if (response.Id == order.Id && response.Model == order.Model &&
                    response.CostMicros >= 0 && response.CostMicros <= order.MaxCostMicros) receipt = response;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // A timeout or invalid receipt can still mean a charge. Do not log provider exceptions.
            }
            if (await RecordAsync(job, receipt, ct) is not { } checking) return true;
            job = checking;
        }
        if (job.State == "checking") await VerifyAsync(job, ct);
        return true;
    }

    internal async Task<MediaJob?> ClaimAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var job = await db.Set<MediaJob>().FromSql($"""
            SELECT * FROM "MediaJobs"
            WHERE "State" = 'reserved' OR ("State" IN ('running','checking') AND "LeaseUntil" <= now())
            ORDER BY "CreatedAt" LIMIT 1 FOR UPDATE SKIP LOCKED
            """).SingleOrDefaultAsync(ct);
        if (job == null) return null;
        var now = await NowAsync(ct);
        if (job.State == "running" && job.Dispatched) job.Discard("uncertain");
        else if (job.ExpiresAt <= now)
        {
            if (!job.Dispatched) await budget.ReleaseAsync(job.Id, ct);
            job.Discard("expired");
        }
        else
        {
            job.State = job.State == "checking" ? "checking" : "running";
            job.LeaseId = Guid.NewGuid();
            job.LeaseUntil = now + Lease;
        }
        await CommitAsync(ct);
        return job;
    }

    internal async Task<MediaOrder?> DispatchAsync(MediaJob claim, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var grant = await access.LockAsync(Owner(claim), claim.Operation, claim.Notice, ct);
        var fits = grant != null && await RetainedStorage.FitsAsync(db, claim.WorkspaceId, 0, grant.StorageLimit, ct) &&
            (claim.Operation != "voice" || await access.HasTranscriptAsync(Owner(claim), claim.TranscriptSha256, ct));
        var now = await budget.LockAsync(ct);
        var job = await LockedAsync(claim, ct);
        if (job is not { State: "running", Dispatched: false }) return null;
        var charge = await db.Set<MediaCharge>().SingleAsync(c => c.Id == job.Id, ct);
        if (!fits || grant == null || job.Model != grant.Offer.Model || job.RightsApprovedAt == null ||
            now.UtcDateTime.Date != (now + Lease).UtcDateTime.Date ||
            job.Operation is "audio" or "voice" && !JobAudio.Allowed(job, grant.Offer) ||
            job.Operation == "voice" && (job.TranscriptSha256 != claim.TranscriptSha256 ||
                job.TranscriptSha256 != MediaCharge.Hash(job.Prompt!)) ||
            await budget.PendingAsync(charge.Person, now, ct) != null ||
            !await budget.FitsAsync(charge, grant.Offer.MaxCostMicros, now, ct))
        {
            job.Discard("failed");
            charge.CostMicros = 0;
            charge.Until = null;
            await CommitAsync(ct);
            return null;
        }

        var order = new MediaOrder(job.Id, job.Operation, job.Model, charge.CostMicros, job.Prompt!, job.Source, job.Mask,
            job.Voice, job.Language, job.Pace);
        job.Dispatched = true;
        job.Prompt = null;
        job.Source = job.Mask = null;
        job.Bytes = job.Operation is "audio" or "voice" ? JobAudio.Maximum : JobImage.Maximum;
        charge.Unconfirmed = true;
        charge.Until = job.LeaseUntil = job.ExpiresAt = now + Lease;
        await CommitAsync(ct);
        return order;
    }

    private async Task<MediaJob?> RecordAsync(MediaJob claim, MediaReceipt? receipt, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var job = await LockedAsync(claim, ct);
        // A cancellation while the gateway worked discards the result, but settle any valid charge.
        if (receipt != null)
            await db.Set<MediaCharge>().Where(c => c.Id == claim.Id && c.Unconfirmed).ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Unconfirmed, false).SetProperty(c => c.Until, (DateTimeOffset?)null)
                .SetProperty(c => c.CostMicros, receipt.CostMicros), ct);
        if (job is { State: "running", Dispatched: true })
        {
            if (receipt == null) job.Discard("uncertain");
            else if (Candidate(job, receipt) is not { } bytes) job.Discard("failed");
            else
            {
                job.State = "checking";
                job.Candidate = bytes;
                job.Bytes = bytes.Length;
                job.LeaseUntil = await NowAsync(ct) + Lease;
                job.ExpiresAt = job.LeaseUntil.Value.AddHours(1);
            }
        }
        await CommitAsync(ct);
        return job?.State == "checking" ? job : null;
    }

    private static byte[]? Candidate(MediaJob job, MediaReceipt receipt)
    {
        if (!receipt.Safe || !receipt.Licensed || job.RightsApprovedAt == null || receipt.Voice != job.Voice) return null;
        return job.Operation switch
        {
            "audio" or "voice" when receipt.Image == null &&
                receipt.Audio is { Length: > 0 and <= JobAudio.Maximum } => receipt.Audio,
            "image" or "edit" when receipt.Audio == null &&
                receipt.Image is { Length: > 0 and <= JobImage.Maximum } => receipt.Image,
            _ => null
        };
    }

    private async Task VerifyAsync(MediaJob claim, CancellationToken ct)
    {
        var clip = claim.Operation is "audio" or "voice";
        var valid = clip ? JobAudio.Valid(claim.Candidate) :
            JobImage.Size(claim.Candidate) is { } size && (claim.Operation == "image" ||
                claim.Operation == "edit" && size.Width == claim.Width && size.Height == claim.Height);
        var digest = valid && clip ? Convert.ToHexStringLower(SHA256.HashData(claim.Candidate!)) : null;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var grant = valid ? await access.LockAsync(Owner(claim), claim.Operation, claim.Notice, ct) : null;
        if (await LockedAsync(claim, ct) is not { State: "checking" } job) return;
        if (grant == null || job.Operation == "voice" && !await access.HasTranscriptAsync(Owner(job), job.TranscriptSha256, ct) ||
            !await RetainedStorage.FitsAsync(db, job.WorkspaceId, 0, grant.StorageLimit, ct))
            job.Discard("failed");
        else
        {
            job.CandidateSha256 = digest;
            job.State = "ready";
            job.LeaseId = null;
            job.LeaseUntil = null;
            job.ExpiresAt = (await NowAsync(ct)).AddHours(24);
        }
        await CommitAsync(ct);
    }

    private static JobOwner Owner(MediaJob job) => new(job.WorkspaceId, job.WorkId, job.Subject);

    private Task<DateTimeOffset> NowAsync(CancellationToken ct) =>
        db.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);

    private Task<MediaJob?> LockedAsync(MediaJob claim, CancellationToken ct) =>
        db.Set<MediaJob>().FromSql($"""
            SELECT * FROM "MediaJobs" WHERE "Id" = {claim.Id} AND "LeaseId" = {claim.LeaseId}
                AND "LeaseUntil" > clock_timestamp() AND "ExpiresAt" > clock_timestamp() FOR UPDATE
            """).SingleOrDefaultAsync(ct);

    private async Task CommitAsync(CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        await db.Database.CommitTransactionAsync(ct);
        db.ChangeTracker.Clear();
    }
}

internal sealed class MediaJobWorker(IServiceScopeFactory scopes, ILogger<MediaJobWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<MediaJobRunner>().ProcessNextAsync(stoppingToken))
                    continue;
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Media job processing interrupted. Outstanding leases will be recovered");
            }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
        }
    }
}
