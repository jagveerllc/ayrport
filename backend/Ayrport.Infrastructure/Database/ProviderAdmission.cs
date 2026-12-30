using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class ProviderLimit
{
    public int Requests { get; init; }
    public long Tokens { get; init; }
    public int Concurrent { get; init; }

    public bool Allows(long reservation) => Requests > 0 && Tokens >= reservation && Concurrent > 0 && reservation > 0;
}

public sealed record Admission(string? Receipt, int? RetryAfter = null, DateTimeOffset? Deadline = null);

/// <summary>
/// One receipt per operator-funded attempt, including unsuccessful calls. Never store a prompt, result,
/// raw identity or title. The person ceiling applies across workspaces. Use the database's UTC day on all hosts.
/// </summary>
public sealed class ProviderAdmission(AyrportDbContext db, ILogger<ProviderAdmission> logger, ProviderBudget budget)
{
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public async Task<Admission> ReserveAsync(string actor, string workspace, string operation, Guid requestId,
        long maximum, ProviderLimit installation, ProviderLimit team, ProviderLimit person, CancellationToken ct,
        long maximumMicros = 0)
    {
        if (requestId == Guid.Empty || string.IsNullOrWhiteSpace(operation) || !installation.Allows(maximum) ||
            !team.Allows(maximum) || !person.Allows(maximum) || !budget.Allows(maximumMicros))
            throw new ArgumentException("An operation and positive limits are required.");

        var member = Hash(actor);
        var group = Hash(workspace);
        var receipt = Hash(JsonSerializer.Serialize(new { member, group, operation, requestId }));
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        var now = await ProviderBudget.LockAsync(db, ct);
        if (await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM "ProviderReservations" WHERE "Receipt" = {receipt}
            """).AnyAsync(ct)) return new(null);

        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        // Never issue a grant that can dispatch on a different UTC accounting day.
        if (now.AddMinutes(1) >= day.AddDays(1)) return new(null, 60);
        var totals = await db.Database.SqlQuery<Usage>($"""
            SELECT scope AS "Scope", count(*) FILTER (WHERE "Started" >= {day}) AS "Requests",
                coalesce(sum("Tokens") FILTER (WHERE "Started" >= {day}), 0) AS "Tokens",
                count(*) FILTER (WHERE "Lease" > {now}) AS "Running",
                min("Lease") FILTER (WHERE "Lease" > {now}) AS "Next"
            FROM "ProviderReservations"
            CROSS JOIN (VALUES (0), (1), (2)) AS levels(scope)
            WHERE ("Started" >= {day} OR "Lease" > {now})
                AND (scope = 0 OR (scope = 1 AND "Workspace" = {group}) OR (scope = 2 AND "Person" = {member}))
            GROUP BY scope ORDER BY scope
            """).ToListAsync(ct);

        ProviderLimit[] limits = [installation, team, person];
        DateTimeOffset? retry = null;
        for (var index = 0; index < limits.Length; index++)
        {
            // A first request can already reach the alert threshold on a small installation.
            var usage = totals.Find(row => row.Scope == index) ?? new Usage(index, 0, 0, 0, null);
            var limit = limits[index];
            if (usage.Requests >= limit.Requests || usage.Tokens + maximum > limit.Tokens) retry = day.AddDays(1);
            if (usage.Running >= limit.Concurrent && (retry is null || retry < usage.Next)) retry = usage.Next;
            if (usage.Requests + 1 >= limit.Requests * .8 || usage.Tokens + maximum >= limit.Tokens * .8m)
                logger.LogWarning("Provider allowance reached 80 percent for scope {Scope}", usage.Scope);
        }
        if (!await budget.FitsAsync(db, member, group, maximumMicros, now, logger, ct)) retry = day.AddDays(1);
        if (retry is { } after) return new(null, (int)Math.Ceiling((after - now).TotalSeconds));

        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "ProviderReservations" ("Receipt", "Workspace", "Person", "Started", "Lease", "Tokens", "CostMicros", "Unconfirmed")
            VALUES ({receipt}, {group}, {member}, {now}, {now.AddSeconds(60)}, {maximum}, {maximumMicros}, TRUE)
            """, ct);
        await transaction.CommitAsync(ct);
        return new(receipt, Deadline: now.AddSeconds(50));
    }

    // A timeout, crash, lost response or missing accounting keeps the maximum. An expired lease only
    // restores concurrency. A known result may return unused tokens, never the attempt itself.
    public async Task SettleAsync(string receipt, long? known, CancellationToken ct, long? knownMicros = null)
    {
        var changed = await db.Database.ExecuteSqlAsync($"""
            UPDATE "ProviderReservations" SET "Lease" = NULL, "Tokens" = coalesce({known}, "Tokens"),
                "CostMicros" = coalesce({knownMicros}, "CostMicros"), "Unconfirmed" = {knownMicros is null}
            WHERE "Receipt" = {receipt} AND "Lease" IS NOT NULL
                AND coalesce({known}, "Tokens") BETWEEN 0 AND "Tokens"
                AND coalesce({knownMicros}, "CostMicros") BETWEEN 0 AND "CostMicros"
            """, ct);
        if (changed != 1) throw new InvalidOperationException("Invalid, missing or already settled provider reservation.");
    }

    public static Task ForgetPersonAsync(AyrportDbContext db, string subject, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"UPDATE \"ProviderReservations\" SET \"Person\" = NULL WHERE \"Person\" = {Hash(subject)}", ct);

    public static Task ForgetWorkspaceAsync(AyrportDbContext db, string workspace, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"UPDATE \"ProviderReservations\" SET \"Workspace\" = NULL WHERE \"Workspace\" = {Hash(workspace)}", ct);

    private sealed record Usage(int Scope, long Requests, decimal Tokens, long Running, DateTimeOffset? Next);
}
