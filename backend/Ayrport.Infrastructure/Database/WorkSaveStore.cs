using System.Data;
using System.Text;
using System.Text.Json;
using Ayrport.Application.WorkServices;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Saves per work and player (<see cref="IWorkSaveStore"/>).</summary>
public sealed class WorkSaveStore(AyrportDbContext db) : IWorkSaveStore
{
    public async Task<IReadOnlyList<SavedSlot>> ListAsync(Guid workId, string subject, CancellationToken ct = default) =>
        await db.WorkSaves.AsNoTracking().Where(s => s.WorkId == workId && s.Subject == subject).OrderBy(s => s.Slot)
            .Select(s => new SavedSlot(s.Slot, s.Revision, s.UpdatedAt, s.SavedBy)).ToListAsync(ct);

    public async Task<StoredSave?> FindAsync(Guid workId, string subject, string slot, CancellationToken ct = default) =>
        await db.WorkSaves.AsNoTracking().Where(s => s.WorkId == workId && s.Subject == subject && s.Slot == slot)
            .Select(s => new StoredSave(new SavedSlot(s.Slot, s.Revision, s.UpdatedAt, s.SavedBy), s.DataJson, s.Before))
            .SingleOrDefaultAsync(ct);

    public async Task<(SaveOutcome Outcome, SavedSlot? Saved)> SaveAsync(SaveWrite write, CancellationToken ct = default)
    {
        var data = write.Data.GetRawText();
        // What the others take up on the disk, which PostgreSQL knows without reading them. The new one counts as it was sent, so
        // the limit may come up to one save early. The lock is for one title: two that save at the same moment can pass the limit
        // together by what is on its way.
        var others = await db.Database.SqlQuery<long>($"""
            SELECT COALESCE(SUM(pg_column_size("DataJson")), 0) AS "Value" FROM "WorkSaves"
            WHERE "Subject" = {write.Subject} AND NOT ("WorkId" = {write.WorkId} AND "Slot" = {write.Slot})
            """).SingleAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await WorkServiceLocks.TakeAsync(db, WorkServiceLocks.Saves(write.WorkId, write.Subject), ct);
        if (await FindAsync(write.WorkId, write.Subject, write.Slot, ct) is { } current)
        {
            if (write.Before != current.Slot.Revision)
                return write.Before == current.Before && JsonElement.DeepEquals(write.Data, JsonElement.Parse(current.DataJson))
                    ? (SaveOutcome.Saved, current.Slot) : (SaveOutcome.Changed, null);
        }
        else if (write.Before is not null) return (SaveOutcome.Changed, null);
        else if (await db.WorkSaves.CountAsync(s => s.WorkId == write.WorkId && s.Subject == write.Subject, ct) >= WorkSaves.MaxSlots)
            return (SaveOutcome.SlotsFull, null);
        if (others + Encoding.UTF8.GetByteCount(data) > WorkSaves.MaxPlayerBytes) return (SaveOutcome.PlayerFull, null);

        // As PostgreSQL keeps it, so that a repeated write gets the same answer.
        var now = write.Now.AddTicks(-(write.Now.Ticks % TimeSpan.TicksPerMicrosecond));
        var revision = await db.Database.SqlQuery<long>($"""
            INSERT INTO "WorkSaves" ("WorkId", "Subject", "Slot", "DataJson", "Revision", "Before", "SavedBy", "UpdatedAt")
            VALUES ({write.WorkId}, {write.Subject}, {write.Slot}, {data}, nextval('"SaveRevisions"'), {write.Before}, {write.SavedBy}, {now})
            ON CONFLICT ("WorkId", "Subject", "Slot") DO UPDATE SET "DataJson" = excluded."DataJson",
                "Revision" = excluded."Revision", "Before" = excluded."Before", "SavedBy" = excluded."SavedBy",
                "UpdatedAt" = excluded."UpdatedAt"
            RETURNING "Revision" AS "Value"
            """).ToListAsync(ct);
        await transaction.CommitAsync(ct);
        return (SaveOutcome.Saved, new(write.Slot, revision.Single(), now, write.SavedBy));
    }

    public async Task<bool> DeleteAsync(Guid workId, string subject, string slot, long? revision, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await WorkServiceLocks.TakeAsync(db, WorkServiceLocks.Saves(workId, subject), ct);
        var saves = db.WorkSaves.Where(s => s.WorkId == workId && s.Subject == subject && s.Slot == slot);
        var empty = await saves.Where(s => s.Revision == revision).ExecuteDeleteAsync(ct) != 0 || !await saves.AnyAsync(ct);
        await transaction.CommitAsync(ct);
        return empty;
    }
}
