using System.Runtime.CompilerServices;
using Ayrport.Application.Players;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>A player's own saves across games, whatever the state of those games.</summary>
public sealed class PlayerSaveStore(AyrportDbContext db) : IPlayerSaveStore
{
    public async IAsyncEnumerable<SaveExportItem> ExportAsync(string subject, Guid? gameId,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var slots = await db.GameSaves.AsNoTracking()
            .Where(s => s.Subject == subject && (gameId == null || s.GameId == gameId))
            .OrderBy(s => s.GameId).ThenBy(s => s.Slot)
            .Select(s => new { s.GameId, s.Slot }).ToListAsync(ct);
        foreach (var slot in slots)
        {
            var item = await (from save in db.GameSaves.AsNoTracking()
                join game in db.Games.AsNoTracking() on save.GameId equals game.Id
                where save.Subject == subject && save.GameId == slot.GameId && save.Slot == slot.Slot
                select new SaveExportItem(save.GameId, game.LiveTitle, save.Slot, save.Revision, save.UpdatedAt,
                    save.DataJson)).SingleOrDefaultAsync(ct);
            // Deleted since the list was read.
            if (item is not null)
                yield return item;
        }
    }

    public async Task<int> DeleteAsync(string subject, Guid? gameId, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.GameSaveMutations.Where(m => m.Subject == subject && (gameId == null || m.GameId == gameId))
            .ExecuteDeleteAsync(ct);
        var deleted = await db.GameSaves.Where(s => s.Subject == subject && (gameId == null || s.GameId == gameId))
            .ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return deleted;
    }
}
