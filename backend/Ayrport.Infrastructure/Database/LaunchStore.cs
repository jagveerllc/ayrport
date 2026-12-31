using Ayrport.Application.Delivery;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Launches, their tickets and sessions, and release inventories (<see cref="ILaunchStore"/>).</summary>
public sealed class LaunchStore(AyrportDbContext db) : ILaunchStore
{
    public void Add(NewLaunch launch) =>
        db.WorkLaunches.Add(new WorkLaunchRecord
        {
            Id = launch.Id, WorkId = launch.WorkId, ReleaseId = launch.ReleaseId, Subject = launch.Subject,
            Preview = launch.Preview, TicketHash = launch.TicketHash,
            TicketExpiresAt = launch.TicketExpiresAt, ApprovedNotice = launch.ApprovedNotice,
            ContinueRevisionId = launch.ContinueRevisionId
        });

    public async Task<LaunchRow?> FindByTicketAsync(Guid launchId, string ticketHash, DateTimeOffset now,
        CancellationToken ct = default) =>
        Row(await db.WorkLaunches.AsNoTracking().SingleOrDefaultAsync(l =>
            l.Id == launchId && l.TicketHash == ticketHash && l.RedeemedAt == null && l.TicketExpiresAt > now, ct));

    public async Task<bool> RedeemAsync(Guid launchId, string sessionHash, DateTimeOffset now,
        DateTimeOffset sessionExpiresAt, CancellationToken ct = default) =>
        await db.WorkLaunches.Where(l => l.Id == launchId && l.RedeemedAt == null && l.TicketExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(l => l.SessionHash, sessionHash)
                .SetProperty(l => l.RedeemedAt, now)
                .SetProperty(l => l.SessionExpiresAt, sessionExpiresAt), ct) != 0;

    public async Task<LaunchRow?> FindBySessionAsync(Guid launchId, string sessionHash, DateTimeOffset now,
        CancellationToken ct = default) =>
        Row(await db.WorkLaunches.AsNoTracking().SingleOrDefaultAsync(l =>
            l.Id == launchId && l.SessionHash == sessionHash && l.SessionExpiresAt > now, ct));

    public async Task<bool> RenewSessionAsync(Guid launchId, DateTimeOffset now, DateTimeOffset expiresAt,
        CancellationToken ct = default) =>
        await db.WorkLaunches.Where(l => l.Id == launchId && l.SessionHash != null && l.SessionExpiresAt > now &&
                l.SessionExpiresAt < expiresAt)
            .ExecuteUpdateAsync(setters => setters.SetProperty(l => l.SessionExpiresAt, expiresAt), ct) != 0;

    public async Task<ReleaseFile?> FindFileAsync(Guid workId, Guid releaseId, string path,
        CancellationToken ct = default) =>
        await db.ReleaseFiles.AsNoTracking()
            .Where(f => f.ReleaseId == releaseId && f.Path == path &&
                        db.WorkReleases.Any(r => r.Id == releaseId && r.WorkId == workId && r.IsValidated && r.ArtifactJson != null))
            .Select(f => new ReleaseFile(f.Bytes, f.Sha256, f.BrotliBytes))
            .SingleOrDefaultAsync(ct);

    private static LaunchRow? Row(WorkLaunchRecord? launch) => launch is null ? null :
        new LaunchRow(launch.Id, launch.WorkId, launch.ReleaseId, launch.Subject, launch.Preview,
            launch.RedeemedAt, launch.SessionExpiresAt, launch.ApprovedNotice, launch.ContinueRevisionId);
}
