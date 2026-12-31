using Ayrport.Application.Previews;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class PreviewStore(AyrportDbContext db) : IPreviewStore
{
    /// <summary>Those of the title's active version.</summary>
    private IQueryable<PreviewRecord> Current(Guid workId) => db.Previews.Where(p => p.WorkId == workId &&
        db.Works.Any(w => w.Id == workId && w.ActiveReleaseId == p.ReleaseId));

    public Task<bool> IsShownAsync(Guid workId, string preview, CancellationToken ct) =>
        Current(workId).AnyAsync(p => p.Name == preview && p.HiddenAt == null, ct);

    public async Task<IReadOnlyList<string>> HiddenAsync(Guid workId, CancellationToken ct) =>
        await db.Previews.Where(p => p.WorkId == workId && p.HiddenAt != null).Select(p => p.Name).ToListAsync(ct);

    // One that no active version had yet has no record. An activation finds this one by its name, and keeps what it says.
    public Task ShowAsync(Guid workId, Guid releaseId, WorkPreview preview, bool shown, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO "Previews" ("Id", "WorkId", "Name", "ReleaseId", "Mode", "HiddenAt")
            VALUES ({Guid.CreateVersion7()}, {workId}, {preview.Id}, {releaseId}, {preview.Mode}, {(shown ? null : now)})
            ON CONFLICT ("WorkId", "Name") DO UPDATE SET "HiddenAt" =
                CASE WHEN {shown} THEN NULL ELSE COALESCE("Previews"."HiddenAt", {now}) END
            """, ct);

    public async Task<PreviewWin?> WinAsync(Guid workId, Guid launchId, string subject, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Who takes the title offline or makes another version active changes this row, and waits until the win is written, or
        // the win waits for them.
        var work = await db.Works.FromSql($"""SELECT *, xmin FROM "Works" WHERE "Id" = {workId} FOR SHARE""")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (work is not { IsPublished: true, Audience: WorkAudience.Public, RetiredAt: null, HiddenAt: null, ActiveReleaseId: { } active })
            return null;
        var won = await (from l in db.WorkLaunches
                         join p in db.Previews on new { l.WorkId, Name = l.Preview } equals new { p.WorkId, Name = (string?)p.Name }
                         where l.Id == launchId && l.WorkId == workId && l.Subject == subject && !l.Test && l.ReleaseId == active &&
                               l.RedeemedAt != null && l.ShownAt != null && l.SessionExpiresAt > now &&
                               p.ReleaseId == active && p.HiddenAt == null && p.Mode == WorkPreview.Challenge
                         select (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (won is not { } preview) return null;
        var first = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "PreviewCompletions" ("WorkId", "PreviewId", "Subject", "CompletedAt")
            VALUES ({workId}, {preview}, {subject}, {now})
            ON CONFLICT ("Subject", "PreviewId") DO NOTHING
            """, ct) == 1;
        await transaction.CommitAsync(ct);
        return new(preview, Completed: true, first);
    }

    public async Task<PreviewProgress> ProgressAsync(Guid workId, IReadOnlyList<string> challenges, string subject, CancellationToken ct)
    {
        var shown = await Current(workId).Where(p => p.HiddenAt == null && challenges.Contains(p.Name))
            .Select(p => new { p.Id, Won = db.PreviewCompletions.Any(c => c.PreviewId == p.Id && c.Subject == subject) }).ToListAsync(ct);
        return new(workId, [.. shown.Where(p => p.Won).Select(p => p.Id)], shown.Count);
    }
}
