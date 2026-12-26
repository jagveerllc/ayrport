using Ayrport.Application.GameServices;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Games' achievements and players' unlocks (<see cref="IGameAchievementStore"/>).</summary>
public sealed class GameAchievementStore(AyrportDbContext db) : IGameAchievementStore
{
    public async Task<IReadOnlyList<Achievement>> DefinitionsAsync(Guid gameId,
        CancellationToken ct = default)
    {
        var json = await db.Games.AsNoTracking().Where(g => g.Id == gameId)
            .Select(g => g.AchievementsJson)
            .FirstOrDefaultAsync(ct);
        return GameAchievements.Parse(json);
    }

    public async Task<AchievementUnlockResult> UnlockAsync(Guid gameId, bool preview, string subject,
        string achievement, DateTimeOffset now, CancellationToken ct = default)
    {
        var hash = PlayStatsStore.SubjectHash(subject);
        // As PostgreSQL keeps it (microseconds), so the first answer and the later ones agree.
        now = now.AddTicks(-(now.Ticks % 10));
        var added = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "GameAchievementUnlocks" ("GameId", "Preview", "SubjectHash", "Achievement", "UnlockedAt")
            VALUES ({gameId}, {preview}, {hash}, {achievement}, {now})
            ON CONFLICT DO NOTHING
            """, ct);
        if (added == 1)
            return new AchievementUnlockResult(now, true);
        var first = await db.GameAchievementUnlocks.AsNoTracking()
            .Where(u => u.GameId == gameId && u.Preview == preview && u.SubjectHash == hash &&
                u.Achievement == achievement)
            .Select(u => u.UnlockedAt).FirstAsync(ct);
        return new AchievementUnlockResult(first, false);
    }

    public async Task<IReadOnlyDictionary<string, DateTimeOffset>> UnlockedAsync(Guid gameId, bool preview,
        string subject, CancellationToken ct = default)
    {
        var hash = PlayStatsStore.SubjectHash(subject);
        return await db.GameAchievementUnlocks.AsNoTracking()
            .Where(u => u.GameId == gameId && u.Preview == preview && u.SubjectHash == hash)
            .ToDictionaryAsync(u => u.Achievement, u => u.UnlockedAt, StringComparer.Ordinal, ct);
    }

    public async Task<AchievementRates> RatesAsync(Guid gameId, DateOnly since, CancellationToken ct = default)
    {
        var players = await db.GameDayPlayers.AsNoTracking()
            .Where(p => p.GameId == gameId && p.Day >= since)
            .Select(p => p.SubjectHash).Distinct().CountAsync(ct);
        if (players == 0)
            return new AchievementRates(0, new Dictionary<string, int>());
        var unlocks = await db.Database.SqlQuery<AchievementUnlockCount>($"""
            SELECT u."Achievement", count(*)::int AS "Players"
            FROM "GameAchievementUnlocks" u
            WHERE u."GameId" = {gameId} AND NOT u."Preview" AND u."SubjectHash" IN (
                SELECT p."SubjectHash" FROM "GameDayPlayers" p WHERE p."GameId" = {gameId} AND p."Day" >= {since})
            GROUP BY u."Achievement"
            """).ToListAsync(ct);
        return new AchievementRates(players,
            unlocks.ToDictionary(u => u.Achievement, u => u.Players, StringComparer.Ordinal));
    }

    public async Task<IReadOnlyDictionary<string, AchievementCounts>> CountsAsync(Guid gameId,
        CancellationToken ct = default)
    {
        var rows = await db.GameAchievementUnlocks.AsNoTracking()
            .Where(u => u.GameId == gameId)
            .GroupBy(u => new { u.Achievement, u.Preview })
            .Select(g => new { g.Key.Achievement, g.Key.Preview, Players = g.Count() })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.Achievement, StringComparer.Ordinal).ToDictionary(g => g.Key,
            g => new AchievementCounts(g.Where(r => !r.Preview).Sum(r => r.Players),
                g.Where(r => r.Preview).Sum(r => r.Players)), StringComparer.Ordinal);
    }

    private sealed record AchievementUnlockCount(string Achievement, int Players);
}
