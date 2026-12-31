using Ayrport.Application.Players;
using Ayrport.Infrastructure.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>What a player answered when a title asked who they are.</summary>
public sealed class WorkNameRecord
{
    public Guid WorkId { get; init; }
    public required string Subject { get; init; }
    public bool Shown { get; init; }
}

public sealed class WorkNameStore(AyrportDbContext db, ProfileDirectory people) : IWorkNameStore
{
    public async Task<bool?> FindChoiceAsync(Guid workId, string subject, CancellationToken ct = default) =>
        await db.WorkNames.Where(n => n.WorkId == workId && n.Subject == subject).Select(n => (bool?)n.Shown).SingleOrDefaultAsync(ct);

    public Task SetAsync(Guid workId, string subject, bool shown, CancellationToken ct = default) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO "WorkNames" ("WorkId", "Subject", "Shown") VALUES ({workId}, {subject}, {shown})
            ON CONFLICT ("WorkId", "Subject") DO UPDATE SET "Shown" = excluded."Shown"
            """, ct);

    // They were asked, so no title asks them again.
    public Task HideAllAsync(string subject, CancellationToken ct = default) =>
        db.WorkNames.Where(n => n.Subject == subject && n.Shown).ExecuteUpdateAsync(set => set.SetProperty(n => n.Shown, false), ct);

    public async Task<IReadOnlyDictionary<string, ProfileSummary>> FindAsync(Guid workId, IReadOnlyCollection<string> subjects,
        string? viewer, CancellationToken ct = default)
    {
        var ids = subjects.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return new Dictionary<string, ProfileSummary>();
        var seen = await people.SeenByAsync(viewer, ct);
        return (await seen.AsNoTracking().Where(p => p.Handle != null && ids.Contains(p.Sub) &&
                db.WorkNames.Any(n => n.WorkId == workId && n.Subject == p.Sub && n.Shown)).ToListAsync(ct))
            .DistinctBy(p => p.Sub).ToDictionary(p => p.Sub!, p => p.Summary(), StringComparer.Ordinal);
    }
}
