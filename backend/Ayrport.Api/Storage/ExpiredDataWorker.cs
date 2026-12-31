using Ayrport.Application.Previews;
using Ayrport.Application.Plays;
using Ayrport.Application.Publishing;
using Ayrport.Application.Sharing;
using Ayrport.Application.Workspaces;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Storage;

/// <summary>
/// Removes rows that are only kept for a while: ended launches, rooms and tickets, works whose files never came, repeated
/// save requests, play history, and shares and invitations that ended. Each kind is its own step, so one that fails never
/// stops the others.
/// </summary>
public sealed class ExpiredDataWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<ExpiredDataWorker> logger) : BackgroundService
{
    private delegate Task<int> Step(AyrportDbContext db, DateTimeOffset now, CancellationToken ct);

    private static readonly (string Name, Step Run)[] Steps =
    [
        ("artifact tests", (db, now, ct) => db.ArtifactTests.Where(t => t.ExpiresAt <= now).ExecuteDeleteAsync(ct)),
        ("launches", (db, now, ct) => db.WorkLaunches.Where(l =>
            l.SessionExpiresAt != null && l.SessionExpiresAt < now ||
            l.SessionExpiresAt == null && l.TicketExpiresAt < now).ExecuteDeleteAsync(ct)),
        ("preview launches", (db, now, ct) =>
            db.PreviewLaunches.Where(l => l.ExpiresAt < now).ExecuteDeleteAsync(ct)),
        ("rooms", (db, now, ct) => db.WorkRooms.Where(r => r.ExpiresAt < now).ExecuteDeleteAsync(ct)),
        ("socket tickets", (db, now, ct) => db.WorkSocketTickets.Where(t => t.ExpiresAt < now).ExecuteDeleteAsync(ct)),
        ("pending works", (db, now, ct) => db.PendingVersions.Where(w => w.ExpiresAt < now).ExecuteDeleteAsync(ct)),
        ("media jobs", MediaJob.SweepAsync),
        ("counts of AI requests", (db, now, ct) =>
        {
            // Yesterday's too: a request of last night may still give its count back.
            var yesterday = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-1);
            return db.AiCallDays.Where(d => d.Day < yesterday).ExecuteDeleteAsync(ct);
        }),
        ("abandoned pictures", (db, now, ct) => new WorkMediaRepository(db).DiscardAbandonedAsync(now, ct)),
        // Charges stop counting after one minute. Remove the hashes even when nobody posts again.
        ("withdrawn comment limits", (db, now, ct) => db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "WithdrawnPostLimits" WHERE "CreatedAt" <= {now.AddMinutes(-1)}
            """, ct)),
        ("save requests", (db, now, ct) =>
        {
            var week = now.AddDays(-7);
            return db.WorkSaveMutations.Where(m => m.CreatedAt < week).ExecuteDeleteAsync(ct);
        }),
        // Who played on a day is kept only as long as the studio's window needs it.
        ("daily players", (db, now, ct) =>
        {
            var day = PlayerDays(now);
            return db.WorkDayPlayers.Where(p => p.Day < day).ExecuteDeleteAsync(ct);
        }),
        ("plays", (db, now, ct) =>
        {
            var day = PlayerDays(now);
            return db.WorkPlays.Where(p => p.Day < day).ExecuteDeleteAsync(ct);
        }),
        ("errors of plays", (db, now, ct) =>
        {
            var day = PlayerDays(now);
            return db.WorkErrors.Where(e => e.Day < day).ExecuteDeleteAsync(ct);
        }),
        // A work leaves a player's "Recently played" half a year after they last started it.
        ("recently played works", (db, now, ct) =>
        {
            var recent = now.AddDays(-PlayStats.RecentDays);
            return db.PlayerRecentWorks.Where(r => r.LastPlayedAt < recent).ExecuteDeleteAsync(ct);
        }),
        ("seen cards", (db, now, ct) =>
        {
            var kept = now.AddDays(-ISeenCards.KeptDays);
            return db.SeenCards.Where(c => c.SeenAt < kept).ExecuteDeleteAsync(ct);
        }),
        ("ended shares", (db, now, ct) =>
        {
            var ended = now - ShareInvitationTokens.KeptAfterEnd;
            return db.WorkPlayGrants.Where(g => g.ExpiresAt < ended).ExecuteDeleteAsync(ct);
        }),
        // An email address stays only with a share that gives access. The invitation it came from stays with it, for the
        // name of whoever sent it. An expired invitation whose addressee asks for a new one waits for its editors.
        ("ended invitations", (db, now, ct) =>
        {
            var ended = now - ShareInvitationTokens.KeptAfterEnd;
            return db.WorkShareInvitations.Where(i =>
                    i.Status == InvitationStatus.Pending || i.Status == InvitationStatus.Expired
                        ? i.ExpiresAt < ended && (i.AskedAt == null || i.AskedAt < ended)
                        : i.RespondedAt < ended && !(i.Status == InvitationStatus.Accepted && db.WorkPlayGrants.Any(g =>
                            g.WorkId == i.WorkId && g.Subject == i.RespondedBySubject && g.Email == i.Email &&
                            (g.ExpiresAt == null || g.ExpiresAt > now))))
                .ExecuteDeleteAsync(ct);
        })
    ];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await SweepAsync(stoppingToken);
            await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken);
        }
    }

    /// <summary>Runs every step once and returns the names of those that failed, which are logged.</summary>
    public async Task<IReadOnlyList<string>> SweepAsync(CancellationToken ct)
    {
        var failed = new List<string>();
        foreach (var (name, run) in Steps)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await run(scope.ServiceProvider.GetRequiredService<AyrportDbContext>(), clock.GetUtcNow(), ct);
            }
            catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                failed.Add(name);
                logger.LogError(error, "Removing expired {Kind} failed", name);
            }
        }
        return failed;
    }

    private static DateOnly PlayerDays(DateTimeOffset now) =>
        DateOnly.FromDateTime(now.UtcDateTime).AddDays(-PlayStats.PlayerDays);
}
