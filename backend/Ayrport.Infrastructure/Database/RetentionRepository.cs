using Ayrport.Application.Publishing;
using Ayrport.Application.Retention;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Media;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>The studio's retention reads.</summary>
public sealed class RetentionStore(AyrportDbContext db) : IRetentionStore
{
    public Task<string?> WorkspaceOfAsync(Guid workId, CancellationToken ct = default) =>
        db.Works.AsNoTracking().Where(g => g.Id == workId && g.RetiredAt == null)
            .Select(g => g.WorkspaceId).SingleOrDefaultAsync(ct);

    public async Task<WorkRetentionFacts?> GetWorkAsync(Guid workId, CancellationToken ct = default)
    {
        var work = await db.Works.AsNoTracking().Where(g => g.Id == workId && g.RetiredAt == null)
            .Select(g => new
            {
                g.WorkspaceId, g.HiddenAt, g.ActiveReleaseId,
                HasBuilds = db.WorkReleases.Any(r => r.WorkId == g.Id && r.IsValidated)
            }).SingleOrDefaultAsync(ct);
        if (work is null)
            return null;
        var lostAt = await db.WorkspaceRetention.AsNoTracking().Where(w => w.WorkspaceId == work.WorkspaceId)
            .Select(w => w.PublishingLostAt).SingleOrDefaultAsync(ct);
        var inactive = await RetentionRepository.Unpinned(db).AsNoTracking()
            .Where(r => r.WorkId == workId && r.IsValidated && r.Id != work.ActiveReleaseId)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new InactiveRelease(r.Id, r.InactiveSince))
            .ToListAsync(ct);
        return new WorkRetentionFacts(work.WorkspaceId, work.HasBuilds, work.HiddenAt, lostAt, inactive,
            await RetentionRepository.PolicySinceAsync(db, ct));
    }

    public async Task<ReleasePackageFiles?> GetPackageAsync(Guid workId, Guid releaseId,
        CancellationToken ct = default)
    {
        // The community grant allows restoration in Studio, not exporting the work for redistribution.
        var slug = await db.Works.AsNoTracking().Where(g => g.Id == workId && g.RetiredAt == null &&
                !db.RemixCopies.Any(c => c.WorkId == g.Id) &&
                db.WorkReleases.Any(r => r.Id == releaseId && r.WorkId == g.Id && r.IsValidated))
            .Select(g => g.Slug).SingleOrDefaultAsync(ct);
        if (slug is null)
            return null;
        var files = await db.ReleaseFiles.AsNoTracking().Where(f => f.ReleaseId == releaseId)
            .OrderBy(f => f.Path).Select(f => new PackageFile(f.Path, f.Bytes)).ToListAsync(ct);
        return new ReleasePackageFiles(releaseId, slug, files);
    }
}

/// <summary>
/// The retention worker's database side. Every change is idempotent: running a pass again changes nothing it
/// already changed. Removing builds only marks them (releases invalidated); the cleanup that follows deletes their
/// files from storage first and their file rows after.
/// </summary>
public sealed class RetentionRepository(AyrportDbContext db)
{
    public static async Task<IReadOnlyDictionary<RetentionCategory, DateTimeOffset>> PolicySinceAsync(
        AyrportDbContext db, CancellationToken ct)
    {
        var rows = await db.RetentionPolicies.AsNoTracking().ToListAsync(ct);
        var result = new Dictionary<RetentionCategory, DateTimeOffset>();
        foreach (var row in rows)
            if (Enum.TryParse<RetentionCategory>(row.Category, out var category))
                result[category] = row.EnabledAt;
        return result;
    }

    /// <summary>
    /// Records when each period was first set (a row per set period, kept while it stays set) and forgets the ones
    /// cleared, so setting one again starts a full period afresh. Returns the set periods' start.
    /// </summary>
    public async Task<IReadOnlyDictionary<RetentionCategory, DateTimeOffset>> SyncPoliciesAsync(
        RetentionOptions options, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var category in Enum.GetValues<RetentionCategory>())
        {
            var name = category.ToString();
            if (options.Days(category) is null)
                await db.RetentionPolicies.Where(p => p.Category == name).ExecuteDeleteAsync(ct);
            else
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "RetentionPolicies" ("Category", "EnabledAt") VALUES ({name}, {now})
                    ON CONFLICT DO NOTHING
                    """, ct);
        }
        return await PolicySinceAsync(db, ct);
    }

    /// <summary>
    /// Keeps <see cref="WorkReleaseRecord.InactiveSince"/> right where the code that moves a work's active release
    /// didn't (an older release, a failed second write): set on validated releases that aren't active, cleared on
    /// active ones.
    /// </summary>
    public async Task<int> TrackInactiveReleasesAsync(DateTimeOffset now, CancellationToken ct)
    {
        var started = await db.WorkReleases.Where(r => r.IsValidated && r.InactiveSince == null &&
                !db.Works.Any(g => g.ActiveReleaseId == r.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.InactiveSince, now), ct);
        await db.WorkReleases.Where(r => r.InactiveSince != null && db.Works.Any(g => g.ActiveReleaseId == r.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.InactiveSince, (DateTimeOffset?)null), ct);
        return started;
    }

    /// <summary>The workspaces that own works that aren't retired.</summary>
    public async Task<IReadOnlyList<string>> WorkspacesWithWorksAsync(CancellationToken ct) =>
        await db.Works.AsNoTracking().Where(g => g.RetiredAt == null).Select(g => g.WorkspaceId).Distinct()
            .OrderBy(id => id).ToListAsync(ct);

    /// <summary>
    /// Records when each workspace's publishing right ended: its past paid-through time when known, else when first seen
    /// ended. Cleared once it is active again.
    /// </summary>
    public async Task RecordStandingsAsync(IReadOnlyDictionary<string, WorkspaceStanding> standings, DateTimeOffset now,
        CancellationToken ct)
    {
        var ids = standings.Keys.ToArray();
        var rows = await db.WorkspaceRetention.Where(w => ids.Contains(w.WorkspaceId))
            .ToDictionaryAsync(w => w.WorkspaceId, StringComparer.Ordinal, ct);
        foreach (var (id, standing) in standings)
        {
            var row = rows.GetValueOrDefault(id);
            if (!standing.Ended)
            {
                if (row is not null) row.PublishingLostAt = null;
                continue;
            }
            if (row is null) db.WorkspaceRetention.Add(row = new WorkspaceRetentionRecord { WorkspaceId = id });
            if (standing.EndedAt is { } ended && !(row.PublishingLostAt >= ended))
                // Paid through a later time than the lapse recorded: it was renewed since, between two passes, and
                // lapsed again. The new lapse starts a new period, as if this pass had seen it active.
                row.PublishingLostAt = ended;
            else
                row.PublishingLostAt ??= now;
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>When each workspace whose right has ended was first seen so.</summary>
    public async Task<IReadOnlyDictionary<string, DateTimeOffset>> PublishingLostAsync(
        IReadOnlyCollection<string> workspaceIds, CancellationToken ct)
    {
        var ids = workspaceIds.ToArray();
        return await db.WorkspaceRetention.AsNoTracking()
            .Where(w => ids.Contains(w.WorkspaceId) && w.PublishingLostAt != null)
            .ToDictionaryAsync(w => w.WorkspaceId, w => w.PublishingLostAt!.Value, StringComparer.Ordinal, ct);
    }

    /// <summary>Works of these workspaces, not retired, that still have builds.</summary>
    public async Task<IReadOnlyList<Guid>> WorksWithBuildsAsync(IReadOnlyCollection<string> workspaceIds,
        CancellationToken ct)
    {
        var ids = workspaceIds.ToArray();
        return await db.Works.AsNoTracking().Where(g => ids.Contains(g.WorkspaceId) && g.RetiredAt == null &&
                db.WorkReleases.Any(r => r.WorkId == g.Id && r.IsValidated))
            .Select(g => g.Id).ToListAsync(ct);
    }

    /// <summary>Hidden works, not retired, with builds: hidden at <paramref name="cutoff"/> or earlier.</summary>
    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> HiddenWorksDueAsync(
        DateTimeOffset cutoff, CancellationToken ct) =>
        await HiddenWorks().Where(g => g.HiddenAt <= cutoff).OrderBy(g => g.Id).Take(500)
            .ToDictionaryAsync(g => g.Id, g => g.HiddenAt!.Value, ct);

    private IQueryable<WorkRecord> HiddenWorks() =>
        db.Works.AsNoTracking().Where(g => g.HiddenAt != null && g.RetiredAt == null &&
            db.WorkReleases.Any(r => r.WorkId == g.Id && r.IsValidated));

    public async Task<int> RemoveHiddenBuildsAsync(IReadOnlyDictionary<Guid, DateTimeOffset> due,
        DateTimeOffset now, CancellationToken ct)
    {
        if (due.Count == 0) return 0;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var ids = due.Keys.ToArray();
        // Wait for concurrent moderation first. The second statement sees any newly committed decision.
        await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM "Works" WHERE "Id" = ANY({ids}) ORDER BY "Id" FOR UPDATE
            """).ToListAsync(ct);
        var current = await HiddenWorks().Where(g => ids.Contains(g.Id)).Select(g => new { g.Id, g.HiddenAt }).ToListAsync(ct);
        var unchanged = current.Where(g => due[g.Id] == g.HiddenAt).Select(g => g.Id).ToArray();
        var removed = await InvalidateAsync(unchanged, now, ct);
        await transaction.CommitAsync(ct);
        return removed;
    }

    /// <summary>Removes the works' builds: every validated release invalidated (no active one, so unpublished). Returns the releases.</summary>
    public async Task<int> RemoveBuildsAsync(IReadOnlyCollection<Guid> workIds, DateTimeOffset now, CancellationToken ct)
    {
        if (workIds.Count == 0)
            return 0;
        var ids = workIds.ToArray();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var releases = await InvalidateAsync(ids, now, ct);
        await transaction.CommitAsync(ct);
        return releases;
    }

    private async Task<int> InvalidateAsync(Guid[] ids, DateTimeOffset now, CancellationToken ct)
    {
        if (ids.Length == 0) return 0;
        var releases = await db.WorkReleases.Where(r => ids.Contains(r.WorkId) && r.IsValidated)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsValidated, false)
                .SetProperty(r => r.ArtifactJson, (string?)null), ct);
        await db.Works.Where(g => ids.Contains(g.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.ActiveReleaseId, (Guid?)null)
                .SetProperty(g => g.IsPublished, false).SetProperty(g => g.UpdatedAt, now), ct);
        return releases;
    }

    // Keep the version a project draft references, and the newest one of a title that has no active version: it may
    // be all that its maker has. This exception applies only to inactive-version expiry, never to moderation, lost
    // publishing rights or erasure.
    internal static IQueryable<WorkReleaseRecord> Unpinned(AyrportDbContext db) =>
        db.WorkReleases.Where(r => !db.WorkDrafts.Any(d => d.WorkId == r.WorkId && d.ReleaseId == r.Id) &&
            (db.Works.Any(g => g.Id == r.WorkId && g.ActiveReleaseId != null) ||
             db.WorkReleases.Any(n => n.WorkId == r.WorkId && n.IsValidated && n.CreatedAt > r.CreatedAt)));

    /// <summary>Claim the release against activation and its title against draft saves. Busy rows wait for
    /// another pass. The second statement sees any draft that committed just before we took the locks.</summary>
    public async Task<int> RemoveInactiveReleasesAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var due = await db.Database.SqlQuery<Guid>($"""
            SELECT r."Id" AS "Value" FROM "WorkReleases" r JOIN "Works" g ON g."Id" = r."WorkId"
            WHERE r."IsValidated" AND r."InactiveSince" <= {cutoff} AND g."ActiveReleaseId" IS DISTINCT FROM r."Id"
            FOR NO KEY UPDATE OF r, g SKIP LOCKED
            """).ToListAsync(ct);
        if (due.Count == 0) return 0;
        var removed = await Unpinned(db).Where(r => due.Contains(r.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsValidated, false)
                .SetProperty(r => r.ArtifactJson, (string?)null), ct);
        await transaction.CommitAsync(ct);
        return removed;
    }

    /// <summary>
    /// Package uploads still waiting or processing since <paramref name="cutoff"/> or earlier fail with
    /// <see cref="PackageRejections.UploadExpired"/>; returns the ones it failed, for their files to be deleted. One statement,
    /// conditional on the status: an upload a worker is committing (<see cref="UploadTransitions"/>) is waited for
    /// and then left alone once it is Ready, and a worker that comes second finds it no longer processing.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ExpireUploadsAsync(DateTimeOffset cutoff, DateTimeOffset now,
        CancellationToken ct)
    {
        var (pending, processing, failed) = (nameof(WorkUploadStatus.Pending), nameof(WorkUploadStatus.Processing),
            nameof(WorkUploadStatus.Failed));
        return await db.Database.SqlQuery<Guid>($"""
            UPDATE "WorkUploads" SET "Status" = {failed}, "ErrorCode" = {PackageRejections.UploadExpired}, "FinishedAt" = {now}
            WHERE "Status" IN ({pending}, {processing}) AND "ReleaseId" IS NULL
                AND ("StartedAt" IS NULL OR "StartedAt" <= {cutoff})
                AND NOT EXISTS (SELECT 1 FROM "WorkReleases" r WHERE r."Id" = "WorkUploads"."Id")
                AND "Id" IN (
                SELECT "Id" FROM "WorkUploads"
                WHERE "CreatedAt" <= {cutoff} AND "Status" IN ({pending}, {processing})
                  AND ("StartedAt" IS NULL OR "StartedAt" <= {cutoff}) AND "ReleaseId" IS NULL
                  AND NOT EXISTS (SELECT 1 FROM "WorkReleases" r WHERE r."Id" = "WorkUploads"."Id")
                ORDER BY "CreatedAt" LIMIT 500)
            RETURNING "Id" AS "Value"
            """).ToListAsync(ct);
    }

    /// <summary>
    /// Image uploads still waiting or processing since <paramref name="cutoff"/> or earlier are tombstoned, so the
    /// media cleanup deletes their source and then their rows. Returns how many.
    /// </summary>
    public Task<int> ExpireMediaUploadsAsync(DateTimeOffset cutoff, DateTimeOffset now, CancellationToken ct) =>
        db.WorkMedia.Where(m => m.DeletedAt == null && m.CreatedAt <= cutoff && !m.IsLive &&
                (m.StartedAt == null || m.StartedAt <= cutoff) &&
                !db.WorkMediaRenditions.Any(r => r.MediaId == m.Id) &&
                (m.Status == WorkMediaStatus.Pending ||
                 m.Status == WorkMediaStatus.Processing))
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.DeletedAt, now), ct);

    /// <summary>Records that an expired upload's files are gone.</summary>
    public Task MarkUploadArtifactsDeletedAsync(Guid uploadId, DateTimeOffset now, CancellationToken ct) =>
        db.WorkUploads.Where(u => u.Id == uploadId && u.ArtifactsDeletedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.ArtifactsDeletedAt, now), ct);
}

/// <summary>
/// A package upload's status changes by the processing workers, each conditional on the status the worker read, so a
/// worker and the retention policy's expiry (<see cref="RetentionRepository.ExpireUploadsAsync"/>) never overwrite
/// each other: the second to write changes nothing, and a worker that comes second backs off.
/// </summary>
public static class UploadTransitions
{
    /// <summary>
    /// Starts processing an upload still in the status (and start time) the worker read. False when it changed since:
    /// another worker took it, or it expired.
    /// </summary>
    public static async Task<bool> StartAsync(AyrportDbContext db, Guid uploadId, WorkUploadStatus status,
        DateTimeOffset? startedAt, DateTimeOffset now, CancellationToken ct) =>
        await db.WorkUploads.Where(u => u.Id == uploadId && u.Status == status && u.StartedAt == startedAt)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, WorkUploadStatus.Processing)
                .SetProperty(u => u.StartedAt, now), ct) == 1;

    /// <summary>
    /// Records a processing upload's result (<see cref="WorkUploadStatus.Ready"/> with its release, or
    /// <see cref="WorkUploadStatus.Failed"/> with an error code). In the commit's transaction it holds the upload's row
    /// until the commit. False when the upload is no longer processing (it expired meanwhile): nothing is written.
    /// </summary>
    public static async Task<bool> FinishAsync(AyrportDbContext db, Guid uploadId, WorkUploadStatus status,
        string? errorCode, Guid? releaseId, DateTimeOffset now, CancellationToken ct, string? errorFile = null) =>
        await db.WorkUploads.Where(u => u.Id == uploadId && u.Status == WorkUploadStatus.Processing)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, status).SetProperty(u => u.ErrorCode, errorCode)
                .SetProperty(u => u.ErrorFile, errorFile).SetProperty(u => u.ReleaseId, releaseId).SetProperty(u => u.FinishedAt, now), ct) == 1;

    /// <summary>Puts a processing upload back in the queue (the control plane was down); false when it changed.</summary>
    public static async Task<bool> RequeueAsync(AyrportDbContext db, Guid uploadId, CancellationToken ct) =>
        await db.WorkUploads.Where(u => u.Id == uploadId && u.Status == WorkUploadStatus.Processing)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, WorkUploadStatus.Pending)
                .SetProperty(u => u.StartedAt, (DateTimeOffset?)null), ct) == 1;
}

/// <summary>A worker's commit found its upload no longer processing: the retention policy expired it meanwhile.</summary>
public sealed class UploadNoLongerProcessingException() : Exception("The upload is no longer processing.");

/// <summary>Starts a release's inactive-release clock when it stops being its work's active one.</summary>
public static class ReleaseActivity
{
    public static async Task DeactivateAsync(AyrportDbContext db, Guid? releaseId, DateTimeOffset now,
        CancellationToken ct)
    {
        if (releaseId is { } id)
            await db.WorkReleases.Where(r => r.Id == id && r.InactiveSince == null)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.InactiveSince, now), ct);
    }
}
