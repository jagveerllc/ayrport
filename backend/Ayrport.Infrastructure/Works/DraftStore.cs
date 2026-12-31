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

    public async Task<DraftSnapshot?> FindAsync(Guid workId, CancellationToken ct = default)
    {
        // Keep content, references and counter in a single snapshot. An array avoids sending up to 2 MiB of
        // draft text once per file. Only the current draft's references have a null expiry.
        var row = await db.Database.SqlQuery<DraftRow>($"""
            SELECT d."Content", d."ReleaseId", d."Revision", d."UpdatedAt", d."ReleaseRevision",
                   COALESCE(r."Revision", 0) AS "Counter",
                   ARRAY(SELECT DISTINCT f."Sha256"::text FROM "WorkDraftFiles" f
                         WHERE f."WorkId" = d."WorkId" AND f."Stored" AND f."ExpiresAt" IS NULL
                         ORDER BY 1) AS "Files"
            FROM "Works" g
            LEFT JOIN "WorkDrafts" d ON d."WorkId" = g."Id"
            LEFT JOIN "ReleaseRevisions" r ON r."WorkId" = g."Id"
            WHERE g."Id" = {workId} AND g."RetiredAt" IS NULL
            """).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var value = row is { Content: { } content, Revision: { } revision, UpdatedAt: { } updated }
            ? new WorkDraft(JsonSerializer.Deserialize<JsonElement>(content), row.ReleaseId, revision, updated,
                row.ReleaseRevision?.ToString(CultureInfo.InvariantCulture), row.Files)
            : null;
        return new DraftSnapshot(value, row.Counter);
    }

    public async Task<bool> LockAsync(string workspaceId, Guid workId, CancellationToken ct = default)
    {
        await WorkspaceQuotaLock.AcquireAsync(db, workspaceId, ct);
        return (await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM "Works" WHERE "Id" = {workId} AND "WorkspaceId" = {workspaceId} AND "RetiredAt" IS NULL FOR SHARE
            """).ToListAsync(ct)).Count == 1;
    }

    public Task<bool> HasVersionAsync(Guid workId, Guid releaseId, CancellationToken ct = default) =>
        db.WorkReleases.AnyAsync(r => r.Id == releaseId && r.WorkId == workId && r.IsValidated, ct);

    public Task<bool> StartedFromAsync(Guid workId, Guid releaseId, CancellationToken ct = default) =>
        db.WorkDrafts.AnyAsync(d => d.WorkId == workId && d.ReleaseId == releaseId, ct);

    // Read after the lock statement so READ COMMITTED sees a release that held the title while we waited.
    public Task<DraftState> StateAsync(Guid workId, CancellationToken ct = default) =>
        (from work in db.Works
         where work.Id == workId
         from draft in db.WorkDrafts.Where(d => d.WorkId == work.Id).DefaultIfEmpty()
         from counter in db.ReleaseRevisions.Where(r => r.WorkId == work.Id).DefaultIfEmpty()
         select new DraftState((Guid?)draft.Revision, (int?)draft.Bytes ?? 0, (long?)counter.Revision ?? 0,
             (long?)draft.ReleaseRevision))
            .SingleAsync(ct);

    public Task SaveAsync(NewDraft draft, CancellationToken ct = default) =>
        db.Database.ExecuteSqlAsync($"""
            INSERT INTO "WorkDrafts" ("WorkId", "Content", "Bytes", "ReleaseId", "Revision", "UpdatedAt", "ReleaseRevision")
            VALUES ({draft.WorkId}, {draft.Content}, {draft.Bytes}, {draft.ReleaseId}, {draft.Revision}, {draft.UpdatedAt},
                {draft.ReleaseRevision})
            ON CONFLICT ("WorkId") DO UPDATE SET "Content" = EXCLUDED."Content", "Bytes" = EXCLUDED."Bytes",
                "ReleaseId" = EXCLUDED."ReleaseId", "Revision" = EXCLUDED."Revision", "UpdatedAt" = EXCLUDED."UpdatedAt",
                "ReleaseRevision" = EXCLUDED."ReleaseRevision"
            """, ct);

    public async Task<bool> KeepFilesAsync(Guid workId, IReadOnlyCollection<string> files, DateTimeOffset now, CancellationToken ct = default)
    {
        var held = Held(workId, now);
        if (await held.Where(f => files.Contains(f.Sha256)).Select(f => f.Sha256).Distinct().CountAsync(ct) != files.Count)
            return false;
        await held.Where(f => f.ExpiresAt != null && files.Contains(f.Sha256))
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.ExpiresAt, (DateTimeOffset?)null), ct);
        var (soon, later) = (now + WorkDrafts.FileGrace, now + WorkDrafts.MadeGrace);
        await held.Where(f => f.ExpiresAt == null && !files.Contains(f.Sha256)).ExecuteUpdateAsync(set => set.SetProperty(f => f.ExpiresAt,
            // An ask names the hash of what the model made, and of the picture before it.
            f => db.WorkAsks.Any(ask => ask.WorkId == f.WorkId && ask.Made != null && ask.Made.Contains(f.Sha256)) ? later : soon), ct);
        return true;
    }

    public Task DeleteAsync(Guid workId, CancellationToken ct = default) =>
        db.WorkDrafts.Where(d => d.WorkId == workId).ExecuteDeleteAsync(ct);

    public Task<DraftFile?> FileAsync(Guid workId, string sha256, DateTimeOffset now, CancellationToken ct = default) =>
        Held(workId, now).AsNoTracking().Where(f => f.Sha256 == sha256).OrderBy(f => f.Id)
            .Select(f => new DraftFile(f.Id, f.Bytes)).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlySet<string>> RenewFilesAsync(Guid workId, IReadOnlyCollection<string> files, DateTimeOffset now,
        DateTimeOffset until, CancellationToken ct = default)
    {
        var held = Held(workId, now).Where(f => files.Contains(f.Sha256));
        await held.Where(f => f.ExpiresAt < until).ExecuteUpdateAsync(set => set.SetProperty(f => f.ExpiresAt, until), ct);
        return (await held.Select(f => f.Sha256).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<StoredFile>> VersionFilesAsync(Guid workId, IReadOnlyCollection<string> files,
        CancellationToken ct = default) =>
        await (from file in db.ReleaseFiles
               join release in db.WorkReleases on file.ReleaseId equals release.Id
               where release.WorkId == workId && release.IsValidated && files.Contains(file.Sha256)
               select new StoredFile(file.Sha256, file.Bytes, file.ReleaseId, file.Path)).AsNoTracking().ToListAsync(ct);

    public Task AddFilesAsync(Guid workId, IReadOnlyDictionary<string, DraftFile> files, DateTimeOffset until,
        CancellationToken ct = default)
    {
        db.WorkDraftFiles.AddRange(files.Select(one => new WorkDraftFileRecord
        {
            Id = one.Value.Id, WorkId = workId, Sha256 = one.Key, Bytes = one.Value.Bytes, ExpiresAt = until
        }));
        return db.SaveChangesAsync(ct);
    }

    public async Task<bool> StoredAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default) =>
        await db.WorkDraftFiles.Where(f => ids.Contains(f.Id) && db.Works.Any(g => g.Id == f.WorkId && g.RetiredAt == null))
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.Stored, true), ct) == ids.Count;

    public Task ExpireFilesAsync(IReadOnlyCollection<Guid> ids, DateTimeOffset at, CancellationToken ct = default) =>
        db.WorkDraftFiles.Where(f => ids.Contains(f.Id)).ExecuteUpdateAsync(set => set.SetProperty(f => f.ExpiresAt, at), ct);

    private IQueryable<WorkDraftFileRecord> Held(Guid workId, DateTimeOffset now)
    {
        var soon = now + ClockDifference;
        return db.WorkDraftFiles.Where(f => f.WorkId == workId && f.Stored && (f.ExpiresAt == null || f.ExpiresAt > soon));
    }
}
