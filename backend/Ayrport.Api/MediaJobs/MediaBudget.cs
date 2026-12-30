using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.MediaJobs;

/// <summary>
/// Dollars and text tokens have different budgets. Check all three media scopes under one PostgreSQL lock.
/// No network I/O while holding it. Admission and the reserved job commit in the same transaction.
/// </summary>
internal sealed class MediaBudget(AyrportDbContext db, MediaJobOptions options)
{
    public async Task<DateTimeOffset> LockAsync(CancellationToken ct)
    {
        if (db.Database.CurrentTransaction == null) throw new InvalidOperationException("Media admission needs a transaction.");
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('ayrport:media-spend', 0))", ct);
        return await db.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);
    }

    // Even an erased job can have an outstanding bill. Return only the opaque reference for this
    // person, across workspaces, so an old unresolved charge cannot become an unexplained rate limit.
    public Task<Guid?> PendingAsync(string? person, DateTimeOffset now, CancellationToken ct) =>
        db.Set<MediaCharge>().Where(x => x.Person == person && x.Unconfirmed &&
                (x.Until <= now || !db.Set<MediaJob>().Any(j => j.Id == x.Id && j.State == "running")))
            .OrderBy(x => x.CreatedAt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);

    public async Task<bool> FitsAsync(MediaCharge charge, DateTimeOffset now, CancellationToken ct)
    {
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var ledger = db.Set<MediaCharge>();
        if (charge.CreatedAt < day || charge.Until == null || charge.Until <= now ||
            charge.CostMicros != options.MaxCostMicros) return false;
        var others = ledger.Where(c => c.Id != charge.Id && (c.CreatedAt >= day || c.Until > now));
        return await Fits(others, options.Installation) &&
            await Fits(others.Where(c => c.Workspace == charge.Workspace), options.Workspace) &&
            await Fits(others.Where(c => c.Person == charge.Person), options.Person);

        async Task<bool> Fits(IQueryable<MediaCharge> scope, MediaLimit limit)
        {
            var usage = await scope.GroupBy(c => 1).Select(g => new
            {
                Attempts = g.Count(),
                Live = g.Count(c => c.Until > now),
                Spent = g.Sum(c => (decimal)c.CostMicros)
            }).SingleOrDefaultAsync(ct);
            return usage == null || usage.Attempts < limit.Requests && usage.Live < limit.Concurrent &&
                usage.Spent + charge.CostMicros <= limit.CostMicros;
        }
    }

    public Task ReleaseAsync(Guid id, CancellationToken ct) =>
        db.Set<MediaCharge>().Where(c => c.Id == id && !c.Unconfirmed).ExecuteUpdateAsync(set =>
            set.SetProperty(c => c.CostMicros, 0L).SetProperty(c => c.Until, (DateTimeOffset?)null), ct);
}
