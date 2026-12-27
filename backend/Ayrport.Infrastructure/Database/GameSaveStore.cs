using System.Data;
using System.Text;
using Ayrport.Application.Players;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ayrport.Infrastructure.Database;

/// <summary>Saves per game and player (<see cref="IGameSaveStore"/>).</summary>
public sealed class GameSaveStore(AyrportDbContext db) : IGameSaveStore
{
    public async Task<IReadOnlyList<StoredSave>> ListAsync(Guid gameId, string subject, CancellationToken ct = default) =>
        await db.GameSaves.AsNoTracking()
            .Where(s => s.GameId == gameId && s.Subject == subject)
            .OrderBy(s => s.Slot)
            .Select(s => new StoredSave(s.Slot, s.Revision, s.UpdatedAt, ""))
            .ToListAsync(ct);

    public async Task<StoredSave?> GetAsync(Guid gameId, string subject, string slot, CancellationToken ct = default)
    {
        var row = await db.GameSaves.AsNoTracking().SingleOrDefaultAsync(s =>
            s.GameId == gameId && s.Subject == subject && s.Slot == slot, ct);
        return row is null ? null : new StoredSave(row.Slot, row.Revision, row.UpdatedAt, row.DataJson);
    }

    public async Task<bool> DeleteAsync(Guid gameId, string subject, string slot, Guid revision,
        CancellationToken ct = default) =>
        await db.GameSaves.Where(s => s.GameId == gameId && s.Subject == subject && s.Slot == slot &&
            s.Revision == revision).ExecuteDeleteAsync(ct) != 0;

    public async Task<SaveMutation?> FindMutationAsync(Guid gameId, string subject, string requestKey,
        CancellationToken ct = default)
    {
        var row = await db.GameSaveMutations.AsNoTracking().SingleOrDefaultAsync(m =>
            m.GameId == gameId && m.Subject == subject && m.RequestKey == requestKey, ct);
        return row is null ? null : new SaveMutation(row.Slot, row.DataSha256, row.Precondition, row.Revision,
            row.UpdatedAt);
    }

    public async Task<SaveWriteOutcome> WriteAsync(SaveWrite write, CancellationToken ct = default)
    {
        // What the others take up on the disk, which PostgreSQL knows without reading them. The new one counts as it was sent,
        // so the limit may come up to one save early. Read before the transaction, or two titles that save at the same moment
        // would conflict over it: together they can pass the limit by what is on its way.
        var others = await db.Database.SqlQuery<long>($"""
            SELECT COALESCE(SUM(pg_column_size("DataJson")), 0) AS "Value" FROM "GameSaves"
            WHERE "Subject" = {write.Subject} AND NOT ("GameId" = {write.GameId} AND "Slot" = {write.Slot})
            """).SingleAsync(ct);
        var full = others + Encoding.UTF8.GetByteCount(write.DataJson) > write.MaxPlayerBytes;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            if (write.ExpectedRevision is { } old)
            {
                var changed = await db.GameSaves.Where(s => s.GameId == write.GameId &&
                        s.Subject == write.Subject && s.Slot == write.Slot && s.Revision == old)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(s => s.DataJson, write.DataJson)
                        .SetProperty(s => s.Revision, write.Revision)
                        .SetProperty(s => s.UpdatedAt, write.Now), ct);
                if (changed == 0)
                    return SaveWriteOutcome.RevisionChanged;
                if (full)
                    return SaveWriteOutcome.PlayerLimit;
            }
            else
            {
                // An existing slot fails If-None-Match even at capacity. A retry can then load
                // that slot and merge the other device's changes instead of reporting a quota error.
                var slots = await db.GameSaves.Where(s => s.GameId == write.GameId && s.Subject == write.Subject)
                    .Select(s => s.Slot).ToListAsync(ct);
                if (slots.Contains(write.Slot))
                    return SaveWriteOutcome.RevisionChanged;
                if (slots.Count >= write.MaxSlots)
                    return SaveWriteOutcome.SlotLimit;
                if (full)
                    return SaveWriteOutcome.PlayerLimit;
                db.GameSaves.Add(new GameSaveRecord
                {
                    GameId = write.GameId, Subject = write.Subject, Slot = write.Slot, DataJson = write.DataJson,
                    Revision = write.Revision, UpdatedAt = write.Now
                });
            }
            if (write.RequestKey is not null)
                db.GameSaveMutations.Add(new GameSaveMutationRecord
                {
                    GameId = write.GameId, Subject = write.Subject, RequestKey = write.RequestKey, Slot = write.Slot,
                    DataSha256 = write.DataSha256, Precondition = write.Precondition, Revision = write.Revision,
                    UpdatedAt = write.Now, CreatedAt = write.Now
                });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return SaveWriteOutcome.Written;
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: "23505" } unique)
        {
            // Two first writes of one slot: the second sees the first's row.
            return unique.ConstraintName == "PK_GameSaves"
                ? SaveWriteOutcome.RevisionChanged
                : SaveWriteOutcome.WriteConflict;
        }
        catch (Exception error) when (error is PostgresException { SqlState: "40001" } ||
            error is DbUpdateException { InnerException: PostgresException { SqlState: "40001" } })
        {
            return SaveWriteOutcome.WriteConflict;
        }
    }

    public async Task<IReadOnlyList<MySaveRow>> ListMineAsync(string subject, int take, CancellationToken ct = default) =>
        await (from save in db.GameSaves.AsNoTracking()
               join game in db.Games.AsNoTracking() on save.GameId equals game.Id
               where save.Subject == subject
               orderby save.UpdatedAt descending
               select new MySaveRow(save.GameId, game.LiveTitle, save.Slot, save.Revision, save.UpdatedAt, game.Kind))
            .Take(take).ToListAsync(ct);
}
