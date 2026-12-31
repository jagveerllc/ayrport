using Ayrport.Application.Delivery;
using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Launches, their tickets and sessions, and the files of versions (<see cref="ILaunchStore"/>).</summary>
public sealed class LaunchStore(AyrportDbContext db) : ILaunchStore
{
    public void Add(NewLaunch launch) =>
        db.WorkLaunches.Add(new WorkLaunchRecord
        {
            Id = launch.Launch.Id, WorkId = launch.Launch.WorkId, ReleaseId = launch.Launch.ReleaseId, Subject = launch.Launch.Subject,
            Test = launch.Launch.Test, Preview = launch.Launch.Preview, Files = launch.Launch.Files is { } files ? [.. files] : null,
            ApprovedNotice = launch.Launch.ApprovedNotice, TicketHash = launch.TicketHash, TicketExpiresAt = launch.TicketExpiresAt,
            ShownAt = launch.ShownAt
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

    public async Task<bool> ShowAsync(Guid workId, Guid launchId, string? subject, DateTimeOffset now, CancellationToken ct = default) =>
        await db.WorkLaunches.Where(l => l.Id == launchId && l.WorkId == workId && l.Subject == subject && l.ShownAt == null &&
                l.SessionExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(l => l.ShownAt, now), ct) != 0;

    public async Task<DeliveredFile?> FindFileAsync(Guid workId, Guid releaseId, string path, CancellationToken ct = default) =>
        await db.ReleaseFiles.AsNoTracking()
            .Where(f => f.ReleaseId == releaseId && f.Path == path &&
                        db.WorkReleases.Any(r => r.Id == releaseId && r.WorkId == workId && r.IsValidated))
            .Select(f => new DeliveredFile(f.Bytes, f.Sha256, f.Type, f.BrotliBytes))
            .SingleOrDefaultAsync(ct);

    public async Task<string?> FindEntryAsync(Guid workId, Guid releaseId, CancellationToken ct = default) =>
        (await db.WorkReleases.AsNoTracking().SingleOrDefaultAsync(r => r.Id == releaseId && r.WorkId == workId && r.IsValidated, ct))
        ?.Contents is { } contents ? WorkContents.Page(contents.Entry) : null;

    public async Task<long> SizeAsync(Guid releaseId, IReadOnlyCollection<string>? files, IReadOnlyCollection<string> except,
        CancellationToken ct = default) =>
        await db.ReleaseFiles.Where(f => f.ReleaseId == releaseId && (files == null || files.Contains(f.Path)) && !except.Contains(f.Sha256))
            .SumAsync(f => f.Bytes, ct);

    private static LaunchRow? Row(WorkLaunchRecord? launch) => launch is null ? null :
        new(launch.Id, launch.WorkId, launch.ReleaseId, launch.Subject, launch.Test, launch.Preview, launch.Files,
            launch.ApprovedNotice, launch.RedeemedAt, launch.SessionExpiresAt);
}

public sealed class DownloadStore(AyrportDbContext db) : IDownloadStore
{
    public void Add(DownloadRow download, string tokenHash, DateTimeOffset expiresAt) =>
        db.WorkDownloads.Add(new WorkDownloadRecord
        {
            TokenHash = tokenHash, WorkId = download.WorkId, ReleaseId = download.ReleaseId, Subject = download.Subject,
            ForEditors = download.ForEditors, ApprovedNotice = download.ApprovedNotice, ExpiresAt = expiresAt
        });

    public async Task<DownloadRow?> FindAsync(string tokenHash, DateTimeOffset now, CancellationToken ct = default) =>
        await db.WorkDownloads.AsNoTracking().Where(d => d.TokenHash == tokenHash && d.ExpiresAt > now)
            .Select(d => new DownloadRow(d.WorkId, d.ReleaseId, d.Subject, d.ForEditors, d.ApprovedNotice)).SingleOrDefaultAsync(ct);
}
