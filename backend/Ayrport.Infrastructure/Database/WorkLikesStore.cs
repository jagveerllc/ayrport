using Ayrport.Application.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Likes (one row per player and work) and the counts cards show.</summary>
public sealed class WorkLikesStore(AyrportDbContext db) : IWorkLikes
{
    public async Task<int> SetAsync(Guid workId, string subject, bool liked, DateTimeOffset at,
        CancellationToken ct = default)
    {
        if (liked)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "WorkLikes" ("WorkId", "Subject", "CreatedAt") VALUES ({workId}, {subject}, {at})
                ON CONFLICT ("WorkId", "Subject") DO NOTHING
                """, ct);
        else
            await db.WorkLikes.Where(l => l.WorkId == workId && l.Subject == subject).ExecuteDeleteAsync(ct);
        return await db.WorkLikes.CountAsync(l => l.WorkId == workId, ct);
    }

    public Task<bool> IsLikedAsync(Guid workId, string subject, CancellationToken ct = default) =>
        db.WorkLikes.AnyAsync(l => l.WorkId == workId && l.Subject == subject, ct);

    public async Task<IReadOnlyDictionary<Guid, WorkCounts>> CountAsync(IReadOnlyCollection<Guid> workIds,
        CancellationToken ct = default)
    {
        var ids = workIds.Distinct().ToArray();
        var plays = await db.WorkPlayDays.AsNoTracking().Where(d => ids.Contains(d.WorkId))
            .GroupBy(d => d.WorkId).Select(g => new { g.Key, Plays = g.Sum(d => (long)d.Plays) })
            .ToDictionaryAsync(g => g.Key, g => g.Plays, ct);
        var likes = await db.WorkLikes.AsNoTracking().Where(l => ids.Contains(l.WorkId))
            .GroupBy(l => l.WorkId).Select(g => new { g.Key, Likes = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Likes, ct);
        return ids.ToDictionary(id => id,
            id => new WorkCounts(plays.GetValueOrDefault(id), likes.GetValueOrDefault(id)));
    }
}
