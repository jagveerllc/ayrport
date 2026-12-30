using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ayrport.Infrastructure.Database;

/// <summary>Daily USD ceilings (millionths) shared across all operator-funded calls. Missing caps fail closed.</summary>
public sealed class ProviderBudget
{
    public long InstallationMicros { get; init; }
    public long WorkspaceMicros { get; init; }
    public long PersonMicros { get; init; }

    public bool Allows(long maximumMicros) => maximumMicros is > 0 and <= 9007199254740991 &&
        InstallationMicros >= maximumMicros && WorkspaceMicros >= maximumMicros && PersonMicros >= maximumMicros;

    // Serialize admission only. Read committed sees earlier reservations after the wait. Keep the
    // media lock name so existing workers also serialize during a rolling upgrade.
    public static async Task<DateTimeOffset> LockAsync(AyrportDbContext db, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction == null) throw new InvalidOperationException("Admission needs a transaction.");
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended('ayrport:media-spend', 0))", ct);
        return await db.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);
    }

    // Called after LockAsync and before committing the reservation. Rechecking a queued job at
    // dispatch replaces its own reservation. Carry live work across midnight until its lease ends.
    public async Task<bool> FitsAsync(AyrportDbContext db, string? person, string? workspace, long maximumMicros,
        DateTimeOffset now, ILogger logger, CancellationToken ct, Guid? excludingMedia = null)
    {
        if (!Allows(maximumMicros) || workspace == null || person == null) return false;
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var total = await db.Database.SqlQuery<Spend>($"""
            SELECT coalesce(sum("CostMicros"),0) AS "Installation",
                coalesce(sum("CostMicros") FILTER (WHERE "Workspace" = {workspace}),0) AS "Workspace",
                coalesce(sum("CostMicros") FILTER (WHERE "Person" = {person}),0) AS "Person"
            FROM (
                SELECT "Workspace", "Person", "CostMicros" FROM "ProviderReservations"
                WHERE "Started" >= {day} OR "Lease" > {now}
                UNION ALL
                SELECT "Workspace", "Person", "CostMicros" FROM "MediaCharges"
                WHERE ("CreatedAt" >= {day} OR "Until" > {now}) AND "Id" IS DISTINCT FROM {excludingMedia}
            ) AS ledger
            """).SingleAsync(ct);
        return Within("installation", total.Installation, InstallationMicros) &&
            Within("workspace", total.Workspace, WorkspaceMicros) && Within("person", total.Person, PersonMicros);

        bool Within(string scope, decimal spent, long ceiling)
        {
            if (spent + maximumMicros >= ceiling * .8m)
                logger.LogWarning("Provider USD allowance reached 80 percent for {Scope}", scope);
            return spent + maximumMicros <= ceiling;
        }
    }

    private sealed record Spend(decimal Installation, decimal Workspace, decimal Person);
}
