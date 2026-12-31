using Ayrport.Application.WorkServices;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>A player's settings in a title, which tests and every version share. They take up no save slot.</summary>
public sealed class WorkSettingsRecord
{
    public Guid WorkId { get; set; }
    public required string Subject { get; set; }
    public required string DataJson { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Players' settings per work (<see cref="IWorkSettingsStore"/>).</summary>
public sealed class WorkSettingsStore(AyrportDbContext db) : IWorkSettingsStore
{
    private const string None = "{}";

    public async Task<string> LoadAsync(Guid workId, string subject, CancellationToken ct = default) =>
        await db.WorkSettings.Where(row => row.WorkId == workId && row.Subject == subject).Select(row => row.DataJson)
            .SingleOrDefaultAsync(ct) ?? None;

    public async Task<string> UpdateAsync(Guid workId, string subject, Func<string, string> merge, DateTimeOffset now,
        CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await WorkServiceLocks.TakeAsync(db, WorkServiceLocks.Settings(workId, subject), ct);
        var before = await LoadAsync(workId, subject, ct);
        var after = merge(before);
        if (after != before)
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "WorkSettings" ("WorkId", "Subject", "DataJson", "UpdatedAt")
                VALUES ({workId}, {subject}, {after}, {now})
                ON CONFLICT ("WorkId", "Subject") DO UPDATE
                    SET "DataJson" = excluded."DataJson", "UpdatedAt" = excluded."UpdatedAt"
                """, ct);
        await transaction.CommitAsync(ct);
        return after;
    }
}
