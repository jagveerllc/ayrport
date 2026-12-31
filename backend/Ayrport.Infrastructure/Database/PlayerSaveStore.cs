using System.Runtime.CompilerServices;
using Ayrport.Application.Players;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>A player's own saves across works, whatever the state of those works.</summary>
public sealed class PlayerSaveStore(AyrportDbContext db) : IPlayerSaveStore
{
    public async IAsyncEnumerable<SaveExportItem> ExportAsync(string subject, Guid? workId,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var slots = await db.WorkSaves.AsNoTracking()
            .Where(s => s.Subject == subject && (workId == null || s.WorkId == workId))
            .OrderBy(s => s.WorkId).ThenBy(s => s.Slot)
            .Select(s => new { s.WorkId, s.Slot }).ToListAsync(ct);
        foreach (var slot in slots)
        {
            var item = await (from save in db.WorkSaves.AsNoTracking()
                join work in db.Works.AsNoTracking() on save.WorkId equals work.Id
                where save.Subject == subject && save.WorkId == slot.WorkId && save.Slot == slot.Slot
                select new SaveExportItem(save.WorkId, work.LiveTitle, save.Slot, save.Revision, save.UpdatedAt,
                    save.DataJson)).SingleOrDefaultAsync(ct);
            // Deleted since the list was read.
            if (item is not null)
                yield return item;
        }
    }

    public async Task<int> DeleteAsync(string subject, Guid? workId, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.WorkSaveMutations.Where(m => m.Subject == subject && (workId == null || m.WorkId == workId))
            .ExecuteDeleteAsync(ct);
        var deleted = await db.WorkSaves.Where(s => s.Subject == subject && (workId == null || s.WorkId == workId))
            .ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return deleted;
    }
}
