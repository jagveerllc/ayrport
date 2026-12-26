using Ayrport.Application.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Likes (one row per player and game) and the counts cards show.</summary>
public sealed class GameLikesStore(AyrportDbContext db) : IGameLikes
{
    public async Task<int> SetAsync(Guid gameId, string subject, bool liked, DateTimeOffset at,
        CancellationToken ct = default)
    {
        if (liked)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "GameLikes" ("GameId", "Subject", "CreatedAt") VALUES ({gameId}, {subject}, {at})
                ON CONFLICT ("GameId", "Subject") DO NOTHING
                """, ct);
        else
            await db.GameLikes.Where(l => l.GameId == gameId && l.Subject == subject).ExecuteDeleteAsync(ct);
        return await db.GameLikes.CountAsync(l => l.GameId == gameId, ct);
    }

    public Task<bool> IsLikedAsync(Guid gameId, string subject, CancellationToken ct = default) =>
        db.GameLikes.AnyAsync(l => l.GameId == gameId && l.Subject == subject, ct);

    public async Task<IReadOnlyDictionary<Guid, GameCounts>> CountAsync(IReadOnlyCollection<Guid> gameIds,
        CancellationToken ct = default)
    {
        var ids = gameIds.Distinct().ToArray();
        var plays = await db.GamePlayDays.AsNoTracking().Where(d => ids.Contains(d.GameId))
            .GroupBy(d => d.GameId).Select(g => new { g.Key, Plays = g.Sum(d => (long)d.Plays) })
            .ToDictionaryAsync(g => g.Key, g => g.Plays, ct);
        var likes = await db.GameLikes.AsNoTracking().Where(l => ids.Contains(l.GameId))
            .GroupBy(l => l.GameId).Select(g => new { g.Key, Likes = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Likes, ct);
        return ids.ToDictionary(id => id,
            id => new GameCounts(plays.GetValueOrDefault(id), likes.GetValueOrDefault(id)));
    }
}
