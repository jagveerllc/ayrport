using System.Runtime.CompilerServices;
using Ayrport.Application.Players;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>A player's own saves across works, whatever the state of those works.</summary>
public sealed class PlayerSaveStore(AyrportDbContext db) : IPlayerSaveStore
{
    public async Task<IReadOnlyList<MySaveView>> ListAsync(string subject, int take, CancellationToken ct = default) =>
        await (from save in db.WorkSaves.AsNoTracking()
               join work in db.Works.AsNoTracking() on save.WorkId equals work.Id
               where save.Subject == subject
               orderby save.UpdatedAt descending
               select new MySaveView(save.WorkId, work.Title, work.Language, save.Slot, save.Revision, save.UpdatedAt))
            .Take(take).ToListAsync(ct);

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
                select new SaveExportItem(save.WorkId, work.Title, save.Slot, save.Revision, save.UpdatedAt,
                    save.DataJson)).SingleOrDefaultAsync(ct);
            // Deleted since the list was read.
            if (item is not null)
                yield return item;
        }
    }

    public Task<int> DeleteAsync(string subject, Guid? workId, CancellationToken ct = default) =>
        db.WorkSaves.Where(s => s.Subject == subject && (workId == null || s.WorkId == workId)).ExecuteDeleteAsync(ct);
}
