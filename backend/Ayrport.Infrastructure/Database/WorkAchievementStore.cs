using Ayrport.Application.WorkServices;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Works' achievements and players' unlocks (<see cref="IWorkAchievementStore"/>).</summary>
public sealed class WorkAchievementStore(AyrportDbContext db) : IWorkAchievementStore
{
    public async Task<IReadOnlyList<Achievement>> DefinitionsAsync(Guid workId,
        CancellationToken ct = default)
    {
        var json = await db.Works.AsNoTracking().Where(g => g.Id == workId)
            .Select(g => g.AchievementsJson)
            .FirstOrDefaultAsync(ct);
        return WorkAchievements.Parse(json);
    }

    public async Task<AchievementUnlockResult> UnlockAsync(Guid workId, bool preview, string subject,
        string achievement, DateTimeOffset now, CancellationToken ct = default)
    {
        var hash = PlayStatsStore.SubjectHash(subject);
        // As PostgreSQL keeps it (microseconds), so the first answer and the later ones agree.
        now = now.AddTicks(-(now.Ticks % 10));
        var added = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "WorkAchievementUnlocks" ("WorkId", "Preview", "SubjectHash", "Achievement", "UnlockedAt")
            VALUES ({workId}, {preview}, {hash}, {achievement}, {now})
            ON CONFLICT DO NOTHING
            """, ct);
        if (added == 1)
            return new AchievementUnlockResult(now, true);
        var first = await db.WorkAchievementUnlocks.AsNoTracking()
            .Where(u => u.WorkId == workId && u.Preview == preview && u.SubjectHash == hash &&
                u.Achievement == achievement)
            .Select(u => u.UnlockedAt).FirstAsync(ct);
        return new AchievementUnlockResult(first, false);
    }

    public async Task<IReadOnlyDictionary<string, DateTimeOffset>> UnlockedAsync(Guid workId, bool preview,
        string subject, CancellationToken ct = default)
    {
        var hash = PlayStatsStore.SubjectHash(subject);
        return await db.WorkAchievementUnlocks.AsNoTracking()
            .Where(u => u.WorkId == workId && u.Preview == preview && u.SubjectHash == hash)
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
            WHERE u."WorkId" = {workId} AND NOT u."Preview" AND u."SubjectHash" IN (
                SELECT p."SubjectHash" FROM "WorkDayPlayers" p WHERE p."WorkId" = {workId} AND p."Day" >= {since})
            GROUP BY u."Achievement"
            """).ToListAsync(ct);
        return new AchievementRates(players,
            unlocks.ToDictionary(u => u.Achievement, u => u.Players, StringComparer.Ordinal));
    }

    public async Task<IReadOnlyDictionary<string, AchievementCounts>> CountsAsync(Guid workId,
        CancellationToken ct = default)
    {
        var rows = await db.WorkAchievementUnlocks.AsNoTracking()
            .Where(u => u.WorkId == workId)
            .GroupBy(u => new { u.Achievement, u.Preview })
            .Select(g => new { g.Key.Achievement, g.Key.Preview, Players = g.Count() })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.Achievement, StringComparer.Ordinal).ToDictionary(g => g.Key,
            g => new AchievementCounts(g.Where(r => !r.Preview).Sum(r => r.Players),
                g.Where(r => r.Preview).Sum(r => r.Players)), StringComparer.Ordinal);
    }

    private sealed record AchievementUnlockCount(string Achievement, int Players);
}
