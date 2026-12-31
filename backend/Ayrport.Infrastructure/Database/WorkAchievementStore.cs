using Ayrport.Application.WorkServices;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Players' unlocks per work (<see cref="IWorkAchievementStore"/>).</summary>
public sealed class WorkAchievementStore(AyrportDbContext db) : IWorkAchievementStore
{
    public async Task<UnlockedAchievement> UnlockAsync(WorkServiceCaller caller, string achievement, DateTimeOffset now,
        CancellationToken ct = default)
    {
        var hash = PlayStatsStore.SubjectHash(caller.Subject);
        // As PostgreSQL keeps it, so the first answer and the later ones agree.
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        if (await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "WorkAchievementUnlocks" ("WorkId", "Test", "SubjectHash", "Achievement", "UnlockedAt")
            VALUES ({caller.WorkId}, {caller.Test}, {hash}, {achievement}, {now})
            ON CONFLICT DO NOTHING
            """, ct) == 1)
            return new(achievement, now, New: true);
        return new(achievement, await db.WorkAchievementUnlocks
            .Where(u => u.WorkId == caller.WorkId && u.Test == caller.Test && u.SubjectHash == hash && u.Achievement == achievement)
            .Select(u => u.UnlockedAt).SingleAsync(ct), New: false);
    }

    public async Task<IReadOnlyDictionary<string, DateTimeOffset>> UnlockedAsync(WorkServiceCaller caller, CancellationToken ct = default)
    {
        var hash = PlayStatsStore.SubjectHash(caller.Subject);
        return await db.WorkAchievementUnlocks.AsNoTracking()
            .Where(u => u.WorkId == caller.WorkId && u.Test == caller.Test && u.SubjectHash == hash)
            .ToDictionaryAsync(u => u.Achievement, u => u.UnlockedAt, StringComparer.Ordinal, ct);
    }

    public async Task<AchievementRates> RatesAsync(Guid workId, DateOnly since, CancellationToken ct = default)
    {
        var players = await db.WorkDayPlayers.AsNoTracking()
            .Where(p => p.WorkId == workId && p.Day >= since)
            .Select(p => p.SubjectHash).Distinct().CountAsync(ct);
        if (players == 0)
            return new AchievementRates(0, new Dictionary<string, int>());
        var unlocks = await db.Database.SqlQuery<AchievementUnlockCount>($"""
            SELECT u."Achievement", count(*)::int AS "Players"
            FROM "WorkAchievementUnlocks" u
            WHERE u."WorkId" = {workId} AND NOT u."Test" AND u."SubjectHash" IN (
                SELECT p."SubjectHash" FROM "WorkDayPlayers" p WHERE p."WorkId" = {workId} AND p."Day" >= {since})
            GROUP BY u."Achievement"
            """).ToListAsync(ct);
        return new AchievementRates(players,
            unlocks.ToDictionary(u => u.Achievement, u => u.Players, StringComparer.Ordinal));
    }

    public async Task<IReadOnlyDictionary<string, AchievementCounts>> CountsAsync(Guid workId,
        CancellationToken ct = default) =>
        await db.WorkAchievementUnlocks.Where(u => u.WorkId == workId).GroupBy(u => u.Achievement)
            .Select(g => new { Id = g.Key, Players = g.Count(u => !u.Test), Tests = g.Count(u => u.Test) })
            .ToDictionaryAsync(g => g.Id, g => new AchievementCounts(g.Players, g.Tests), StringComparer.Ordinal, ct);

    private sealed record AchievementUnlockCount(string Achievement, int Players);
}
