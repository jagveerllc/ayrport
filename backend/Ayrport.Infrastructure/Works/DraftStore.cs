using System.Text.Json;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Works;

public sealed class DraftStore(AyrportDbContext db) : IDraftStore
{
    /// <summary>A file that is about to be removed isn't taken again, whatever the clocks of two servers say.</summary>
    private static readonly TimeSpan ClockDifference = TimeSpan.FromMinutes(1);

    public async Task<WorkDraft?> FindAsync(Guid gameId, CancellationToken ct = default) =>
        await db.WorkDrafts.AsNoTracking().SingleOrDefaultAsync(d => d.GameId == gameId, ct) is { } draft
            ? new WorkDraft(JsonSerializer.Deserialize<JsonElement>(draft.Content), draft.ReleaseId, draft.Revision, draft.UpdatedAt)
            : null;

    public async Task<bool> LockAsync(string workspaceId, Guid gameId, CancellationToken ct = default)
    {
        await WorkspaceQuotaLock.AcquireAsync(db, workspaceId, ct);
        return (await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM "Games" WHERE "Id" = {gameId} AND "RetiredAt" IS NULL FOR SHARE
            """).ToListAsync(ct)).Count == 1;
    }

    public Task<bool> HasVersionAsync(Guid gameId, Guid releaseId, CancellationToken ct = default) =>
        db.GameReleases.AnyAsync(r => r.Id == releaseId && r.GameId == gameId && r.IsValidated, ct);

    public Task<bool> StartedFromAsync(Guid gameId, Guid releaseId, CancellationToken ct = default) =>
        db.WorkDrafts.AnyAsync(d => d.GameId == gameId && d.ReleaseId == releaseId, ct);

    public async Task<(Guid Revision, int Bytes)?> StateAsync(Guid gameId, CancellationToken ct = default) =>
        await db.WorkDrafts.AsNoTracking().Where(d => d.GameId == gameId).Select(d => new { d.Revision, d.Bytes })
            .SingleOrDefaultAsync(ct) is { } draft ? (draft.Revision, draft.Bytes) : null;

    public Task SaveAsync(NewDraft draft, CancellationToken ct = default) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO "WorkDrafts" ("GameId", "Content", "Bytes", "ReleaseId", "Revision", "UpdatedAt")
            VALUES ({draft.GameId}, {draft.Content}, {draft.Bytes}, {draft.ReleaseId}, {draft.Revision}, {draft.UpdatedAt})
            ON CONFLICT ("GameId") DO UPDATE SET "Content" = EXCLUDED."Content", "Bytes" = EXCLUDED."Bytes",
                "ReleaseId" = EXCLUDED."ReleaseId", "Revision" = EXCLUDED."Revision", "UpdatedAt" = EXCLUDED."UpdatedAt"
            """, ct);

    public async Task<bool> KeepFilesAsync(Guid gameId, IReadOnlyCollection<string> files, DateTimeOffset now,
        DateTimeOffset until, CancellationToken ct = default)
    {
        var held = Held(gameId, now);
        if (await held.Where(f => files.Contains(f.Sha256)).Select(f => f.Sha256).Distinct().CountAsync(ct) != files.Count)
            return false;
        await held.Where(f => f.ExpiresAt != null && files.Contains(f.Sha256))
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.ExpiresAt, (DateTimeOffset?)null), ct);
        await held.Where(f => f.ExpiresAt == null && !files.Contains(f.Sha256))
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.ExpiresAt, until), ct);
        return true;
    }

    public Task DeleteAsync(Guid gameId, CancellationToken ct = default) =>
        db.WorkDrafts.Where(d => d.GameId == gameId).ExecuteDeleteAsync(ct);

    public Task<DraftFile?> FileAsync(Guid gameId, string sha256, DateTimeOffset now, CancellationToken ct = default) =>
        Held(gameId, now).AsNoTracking().Where(f => f.Sha256 == sha256).OrderBy(f => f.Id)
            .Select(f => new DraftFile(f.Id, f.Bytes)).FirstOrDefaultAsync(ct);

    public async Task<bool> RenewFileAsync(Guid gameId, string sha256, DateTimeOffset now, DateTimeOffset until,
        CancellationToken ct = default)
    {
        var held = Held(gameId, now).Where(f => f.Sha256 == sha256);
        await held.Where(f => f.ExpiresAt != null).ExecuteUpdateAsync(set => set.SetProperty(f => f.ExpiresAt, until), ct);
        return await held.AnyAsync(ct);
    }

    public Task AddFileAsync(Guid gameId, string sha256, DraftFile file, DateTimeOffset until, CancellationToken ct = default)
    {
        db.WorkDraftFiles.Add(new WorkDraftFileRecord
        {
            Id = file.Id, GameId = gameId, Sha256 = sha256, Bytes = file.Bytes, ExpiresAt = until
        });
        return db.SaveChangesAsync(ct);
    }

    public async Task<bool> StoredAsync(Guid id, CancellationToken ct = default) =>
        await db.WorkDraftFiles.Where(f => f.Id == id && db.Games.Any(g => g.Id == f.GameId && g.RetiredAt == null))
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.Stored, true), ct) == 1;

    public Task ExpireFileAsync(Guid id, DateTimeOffset at, CancellationToken ct = default) =>
        db.WorkDraftFiles.Where(f => f.Id == id).ExecuteUpdateAsync(set => set.SetProperty(f => f.ExpiresAt, at), ct);

    private IQueryable<WorkDraftFileRecord> Held(Guid gameId, DateTimeOffset now)
    {
        var soon = now + ClockDifference;
        return db.WorkDraftFiles.Where(f => f.GameId == gameId && f.Stored && (f.ExpiresAt == null || f.ExpiresAt > soon));
    }
}
