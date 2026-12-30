using System.Globalization;
using System.Text.Json;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Works;

public sealed class DraftStore(AyrportDbContext db) : IDraftStore
{
    /// <summary>A file that is about to be removed isn't taken again, whatever the clocks of two servers say.</summary>
    private static readonly TimeSpan ClockDifference = TimeSpan.FromMinutes(1);

    private sealed record DraftRow(string? Content, Guid? ReleaseId, Guid? Revision, DateTimeOffset? UpdatedAt,
        long? ReleaseRevision, long Counter, string[] Files);

    public async Task<DraftSnapshot?> FindAsync(Guid gameId, CancellationToken ct = default)
    {
        // Keep content, references and counter in a single snapshot. An array avoids sending up to 2 MiB of
        // draft text once per file. Only the current draft's references have a null expiry.
        var row = await db.Database.SqlQuery<DraftRow>($"""
            SELECT d."Content", d."ReleaseId", d."Revision", d."UpdatedAt", d."ReleaseRevision",
                   COALESCE(r."Revision", 0) AS "Counter",
                   ARRAY(SELECT DISTINCT f."Sha256"::text FROM "WorkDraftFiles" f
                         WHERE f."GameId" = d."GameId" AND f."Stored" AND f."ExpiresAt" IS NULL
                         ORDER BY 1) AS "Files"
            FROM "Games" g
            LEFT JOIN "WorkDrafts" d ON d."GameId" = g."Id"
            LEFT JOIN "ReleaseRevisions" r ON r."GameId" = g."Id"
            WHERE g."Id" = {gameId} AND g."RetiredAt" IS NULL
            """).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var value = row is { Content: { } content, Revision: { } revision, UpdatedAt: { } updated }
            ? new WorkDraft(JsonSerializer.Deserialize<JsonElement>(content), row.ReleaseId, revision, updated,
                row.ReleaseRevision?.ToString(CultureInfo.InvariantCulture), row.Files)
            : null;
        return new DraftSnapshot(value, row.Counter);
    }

    public async Task<bool> LockAsync(string workspaceId, Guid gameId, CancellationToken ct = default)
    {
        await WorkspaceQuotaLock.AcquireAsync(db, workspaceId, ct);
        return (await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM "Games" WHERE "Id" = {gameId} AND "WorkspaceId" = {workspaceId} AND "RetiredAt" IS NULL FOR SHARE
            """).ToListAsync(ct)).Count == 1;
    }

    public Task<bool> HasVersionAsync(Guid gameId, Guid releaseId, CancellationToken ct = default) =>
        db.GameReleases.AnyAsync(r => r.Id == releaseId && r.GameId == gameId && r.IsValidated, ct);

    public Task<bool> StartedFromAsync(Guid gameId, Guid releaseId, CancellationToken ct = default) =>
        db.WorkDrafts.AnyAsync(d => d.GameId == gameId && d.ReleaseId == releaseId, ct);

    // Read after the lock statement so READ COMMITTED sees a release that held the title while we waited.
    public Task<DraftState> StateAsync(Guid gameId, CancellationToken ct = default) =>
        (from game in db.Games
         where game.Id == gameId
         from draft in db.WorkDrafts.Where(d => d.GameId == game.Id).DefaultIfEmpty()
         from counter in db.ReleaseRevisions.Where(r => r.GameId == game.Id).DefaultIfEmpty()
         select new DraftState((Guid?)draft.Revision, (int?)draft.Bytes ?? 0, (long?)counter.Revision ?? 0))
            .SingleAsync(ct);

    public Task SaveAsync(NewDraft draft, CancellationToken ct = default) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO "WorkDrafts" ("GameId", "Content", "Bytes", "ReleaseId", "Revision", "UpdatedAt", "ReleaseRevision")
            VALUES ({draft.GameId}, {draft.Content}, {draft.Bytes}, {draft.ReleaseId}, {draft.Revision}, {draft.UpdatedAt},
                {draft.ReleaseRevision})
            ON CONFLICT ("GameId") DO UPDATE SET "Content" = EXCLUDED."Content", "Bytes" = EXCLUDED."Bytes",
                "ReleaseId" = EXCLUDED."ReleaseId", "Revision" = EXCLUDED."Revision", "UpdatedAt" = EXCLUDED."UpdatedAt",
                "ReleaseRevision" = EXCLUDED."ReleaseRevision"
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
        return db.WorkDraftFiles.Where(f => f.GameId == gameId && f.Stored && (f.ExpiresAt == null || f.ExpiresAt > soon ||
            db.ProjectSourceFiles.Any(pin => pin.FileId == f.Id)));
    }
}
