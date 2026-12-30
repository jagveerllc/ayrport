using Ayrport.Application.Publishing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Games' rows for the studio and moderation routes (<see cref="IStudioGameStore"/>).</summary>
public sealed class StudioGameStore(AyrportDbContext db, TitleReader reader) : IStudioGameStore
{
    public async Task<IEditableGame?> FindAsync(Guid gameId, bool edit, CancellationToken ct = default)
    {
        var titles = reader.Titles(db);
        var row = await (edit ? titles : titles.AsNoTracking()).Where(g => g.Id == gameId && g.RetiredAt == null)
            .Select(g => new
            {
                Game = g,
                Credit = db.RemixCopies.Where(c => c.GameId == g.Id).Select(c => c.Credit).FirstOrDefault(),
                Offered = db.RemixGrants.Any(r => r.SourceGameId == g.Id && r.WithdrawnAt == null)
            }).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        row.Game.RemixCredit = row.Credit;
        row.Game.HasRemixGrant = row.Offered;
        return row.Game;
    }

    public void Touch(IEditableGame game, DateTimeOffset now)
    {
        game.UpdatedAt = now;
        db.Entry((GameRecord)game).Property(g => g.UpdatedAt).IsModified = true;
    }

    public async Task<int> CountPublishedUnderQuotaLockAsync(string workspaceId, CancellationToken ct = default)
    {
        await WorkspaceQuotaLock.AcquireAsync(db, workspaceId, ct);
        return await db.Games.CountAsync(g => g.WorkspaceId == workspaceId && g.IsPublished, ct);
    }
}

/// <summary>Validated builds and release details (<see cref="IGameReleaseStore"/>).</summary>
public sealed class GameReleaseStore(AyrportDbContext db) : IGameReleaseStore
{
    public async Task<IEditableRelease?> FindReleaseAsync(Guid gameId, Guid releaseId, bool validatedOnly, bool edit,
        CancellationToken ct = default) =>
        await (edit ? db.GameReleases : db.GameReleases.AsNoTracking()).SingleOrDefaultAsync(r =>
            r.Id == releaseId && r.GameId == gameId && (!validatedOnly || r.IsValidated), ct);

    public async Task<IReadOnlyList<IEditableRelease>> ListValidatedReleasesAsync(Guid gameId,
        CancellationToken ct = default, int offset = 0, int limit = int.MaxValue) =>
        await db.GameReleases.AsNoTracking()
            .Where(r => r.GameId == gameId && r.IsValidated)
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id).Skip(offset).Take(limit).ToListAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, long>> ReleaseSizesAsync(IReadOnlyCollection<Guid> releaseIds,
        CancellationToken ct = default)
    {
        var sizes = await db.ReleaseFiles.AsNoTracking()
            .Where(f => releaseIds.Contains(f.ReleaseId))
            .GroupBy(f => f.ReleaseId)
            .Select(group => new { ReleaseId = group.Key, Bytes = group.Sum(f => f.Bytes) })
            .ToDictionaryAsync(x => x.ReleaseId, x => x.Bytes, ct);
        var documents = await db.GameReleases.AsNoTracking()
            .Where(r => releaseIds.Contains(r.Id) && r.NativeBytes > 0)
            .Select(r => new { r.Id, r.NativeBytes }).ToListAsync(ct);
        foreach (var item in documents) sizes[item.Id] = item.NativeBytes;
        return sizes;
    }

    public async Task<bool> ClaimReleaseAsync(Guid gameId, Guid releaseId, CancellationToken ct = default) =>
        await db.GameReleases.Where(r => r.Id == releaseId && r.GameId == gameId && r.IsValidated)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.InactiveSince, (DateTimeOffset?)null), ct) == 1;

    public Task<bool> BindApprovedPreviewsAsync(Guid gameId, Guid releaseId, DateTimeOffset now, CancellationToken ct) =>
        ApprovedPreviews.ApplyAsync(db, gameId, releaseId, now, ct);

    public Task DeactivateAsync(Guid releaseId, DateTimeOffset now, CancellationToken ct = default) =>
        ReleaseActivity.DeactivateAsync(db, releaseId, now, ct);
}
