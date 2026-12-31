using System.Data;
using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Works;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class WorkMediaRepository(AyrportDbContext db) : IWorkMediaRepository
{
    // Shared by the catalog, Studio and player byte routes. Old rows may still carry live flags.
    private IQueryable<WorkMediaRecord> TitleMedia => db.WorkMedia.AsNoTracking().Where(m =>
        db.Works.Any(g => g.Id == m.WorkId && g.RetiredAt == null));

    private IQueryable<WorkMediaRecord> LiveMedia => TitleMedia.Where(m =>
        m.IsLive && m.DeletedAt == null && m.Status == WorkMediaStatus.Ready);

    public async Task<IReadOnlyList<WorkMediaItem>> ListAsync(Guid workId, CancellationToken ct = default) =>
        await ItemsAsync(TitleMedia.Where(m => m.WorkId == workId && m.DeletedAt == null), ct);

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<WorkMediaItem>>> ListReadyAsync(
        IReadOnlyCollection<Guid> workIds, CancellationToken ct = default)
    {
        var ids = workIds.Distinct().ToArray();
        var items = ids.Length == 0 ? [] : await ItemsAsync(TitleMedia.Where(m =>
            ids.Contains(m.WorkId!.Value) && m.DeletedAt == null && m.Status == WorkMediaStatus.Ready), ct);
        return ids.ToDictionary(id => id,
            id => (IReadOnlyList<WorkMediaItem>)items.Where(item => item.WorkId == id).ToList());
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<WorkMediaItem>>> ListLiveAsync(
        IReadOnlyCollection<Guid> workIds, CancellationToken ct = default)
    {
        var ids = workIds.Distinct().ToArray();
        var items = ids.Length == 0 ? [] : await LiveItemsAsync(LiveMedia.Where(m =>
            ids.Contains(m.WorkId!.Value)), ct);
        return ids.ToDictionary(id => id,
            id => (IReadOnlyList<WorkMediaItem>)items.Where(item => item.WorkId == id).ToList());
    }

    public async Task<WorkMediaItem?> GetLiveAsync(Guid workId, Guid mediaId, CancellationToken ct = default) =>
        (await LiveItemsAsync(LiveMedia.Where(m => m.Id == mediaId && m.WorkId == workId), ct)).SingleOrDefault();

    public async Task<WorkMediaItem?> GetAsync(Guid workId, Guid mediaId, CancellationToken ct = default) =>
        (await ItemsAsync(TitleMedia.Where(m =>
            m.Id == mediaId && m.WorkId == workId && m.DeletedAt == null), ct)).SingleOrDefault();

    // Moderation and publication can change after authorization. Lock even when the
    // item isn't ready and its mutation won't advance the work's metadata revision.
    private Task<WorkRecord?> LockWorkAsync(Guid workId, CancellationToken ct) =>
        db.Works.FromSqlInterpolated($"SELECT *, xmin FROM \"Works\" WHERE \"Id\" = {workId} FOR NO KEY UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);

    public async Task<(MediaAddOutcome Outcome, WorkMediaItem? Item)> AddPendingAsync(NewWorkMedia media, bool draftOnly,
        CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        Guid[] sources = [.. (media.AssetVersionIds ?? []).Distinct()];
        if (sources.Length > 0)
        {
            // Same lock order as a source deletion or workspace erasure. A title-local copy cannot
            // acquire a pin on another workspace, a pending upload, or an already deleted version.
            if (media.WorkspaceId == null) return (MediaAddOutcome.NotFound, null);
            await WorkspaceQuotaLock.AcquireAsync(db, media.WorkspaceId, ct);
            if (!await WorkspaceAsset.ArtworkSourcesAvailableAsync(db, media.WorkspaceId, sources, ct))
                return (MediaAddOutcome.NotFound, null);
        }
        // Serializes uploads to one work, so concurrent requests can't both take the last gallery place.
        var key = "ayrport:work-media:" + media.WorkId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        var work = await LockWorkAsync(media.WorkId, ct);
        if (work is null || work.RetiredAt != null || media.WorkspaceId != null && work.WorkspaceId != media.WorkspaceId)
            return (MediaAddOutcome.NotFound, null);
        if (draftOnly && work.IsPublished)
            return (MediaAddOutcome.PublishRequired, null);
        if (work.HiddenAt != null)
            return (MediaAddOutcome.Hidden, null);
        var live = db.WorkMedia.Where(m => m.WorkId == media.WorkId && m.DeletedAt == null);
        var position = 0;
        if (media.Kind == WorkMediaKind.Logo)
        {
            if (await live.AnyAsync(m => m.Kind == WorkMediaKind.Logo &&
                    (m.Status == WorkMediaStatus.Pending || m.Status == WorkMediaStatus.Processing), ct))
                return (MediaAddOutcome.UploadPending, null);
        }
        else
        {
            var gallery = live.Where(m => m.Kind != WorkMediaKind.Logo);
            if (await gallery.CountAsync(m => m.Status != WorkMediaStatus.Failed, ct) >= WorkMediaLimits.MaxGalleryImages)
                return (MediaAddOutcome.LimitReached, null);
            position = (await gallery.MaxAsync(m => (int?)m.Position, ct) ?? -1) + 1;
        }
        var record = new WorkMediaRecord
        {
            Id = media.Id, WorkId = media.WorkId, PendingVersionId = media.PendingVersionId, Kind = media.Kind, Position = position,
            AltText = media.AltText, Caption = media.Caption, Status = WorkMediaStatus.Pending,
            SourceFormat = media.Header.Format, SourceWidth = media.Header.Width,
            SourceHeight = media.Header.Height, SourceBytes = media.Bytes, SourceSha256 = media.Sha256,
            CreatedBySubject = media.CreatedBySubject, CreatedAt = media.CreatedAt
        };
        db.WorkMedia.Add(record);
        foreach (var source in sources)
            db.Set<MediaAssetOrigin>().Add(new MediaAssetOrigin { MediaId = record.Id, VersionId = source });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (MediaAddOutcome.Added, ToItem(record, []));
    }

    public async Task<(MediaChangeOutcome Outcome, WorkMediaItem? Item)> UpdateAsync(Guid workId, Guid mediaId,
        WorkMediaKind kind, string altText, string? caption, DateTimeOffset now, bool draftOnly,
        CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var work = await LockWorkAsync(workId, ct);
        if (work is null || work.RetiredAt != null)
            return (MediaChangeOutcome.NotFound, null);
        if (draftOnly && work.IsPublished)
            return (MediaChangeOutcome.PublishRequired, null);
        if (work.HiddenAt != null)
            return (MediaChangeOutcome.Hidden, null);
        var record = await db.WorkMedia.SingleOrDefaultAsync(m =>
            m.Id == mediaId && m.WorkId == workId && m.DeletedAt == null, ct);
        if (record is null)
            return (MediaChangeOutcome.NotFound, null);
        if (record.Kind == kind && record.AltText == altText && record.Caption == caption)
            return (MediaChangeOutcome.Unchanged, await GetAsync(workId, mediaId, ct));
        record.Kind = kind;
        record.AltText = altText;
        record.Caption = caption;
        if (record.Status == WorkMediaStatus.Ready)
            await ChangeVisibleMediaAsync(workId, now, ct);
        if (!await TrySaveAsync(ct))
            return (MediaChangeOutcome.Conflict, null);
        await transaction.CommitAsync(ct);
        return (MediaChangeOutcome.Changed, await GetAsync(workId, mediaId, ct));
    }

    public async Task<MediaChangeOutcome> ReorderAsync(Guid workId, IReadOnlyList<Guid> mediaIds,
        DateTimeOffset now, bool draftOnly, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var work = await LockWorkAsync(workId, ct);
        if (work is null || work.RetiredAt != null)
            return MediaChangeOutcome.NotFound;
        if (draftOnly && work.IsPublished)
            return MediaChangeOutcome.PublishRequired;
        if (work.HiddenAt != null)
            return MediaChangeOutcome.Hidden;
        var gallery = await db.WorkMedia.Where(m => m.WorkId == workId && m.DeletedAt == null &&
            m.Kind != WorkMediaKind.Logo).ToListAsync(ct);
        if (gallery.Count != mediaIds.Count || mediaIds.Distinct().Count() != mediaIds.Count ||
            !gallery.Select(m => m.Id).ToHashSet().SetEquals(mediaIds))
            return MediaChangeOutcome.InvalidOrder;
        var readyBefore = Ordered(gallery).Where(m => m.Status == WorkMediaStatus.Ready).Select(m => m.Id).ToList();
        var byId = gallery.ToDictionary(m => m.Id);
        var changed = false;
        for (var index = 0; index < mediaIds.Count; index++)
        {
            var item = byId[mediaIds[index]];
            if (item.Position == index) continue;
            item.Position = index;
            changed = true;
        }
        if (!changed)
            return MediaChangeOutcome.Unchanged;
        var readyAfter = mediaIds.Where(id => byId[id].Status == WorkMediaStatus.Ready).ToList();
        if (!readyBefore.SequenceEqual(readyAfter))
            await ChangeVisibleMediaAsync(workId, now, ct);
        if (!await TrySaveAsync(ct))
            return MediaChangeOutcome.Conflict;
        await transaction.CommitAsync(ct);
        return MediaChangeOutcome.Changed;
    }

    /// <summary>Discard only unlisted pictures from a failed, expired or replaced upload link.</summary>
    public async Task<int> DiscardAbandonedAsync(DateTimeOffset now, CancellationToken ct)
    {
        var abandoned = await TitleMedia.Where(m => m.PendingVersionId != null &&
                m.DeletedAt == null && !m.IsLive &&
                !db.PendingVersions.Any(w => w.Id == m.PendingVersionId && w.State != Application.Works.PendingVersionState.Failed) &&
                db.Works.Any(g => g.Id == m.WorkId && g.HiddenAt == null))
            .OrderBy(m => m.CreatedAt).Take(100).Select(m => new { m.Id, WorkId = m.WorkId!.Value }).ToListAsync(ct);
        var deleted = 0;
        foreach (var picture in abandoned)
        {
            // DeleteAsync locks the title and rechecks the moderation decision.
            if (await DeleteAsync(picture.WorkId, picture.Id, now, ct: ct) == MediaChangeOutcome.Changed) deleted++;
        }
        return deleted;
    }

    public async Task<MediaChangeOutcome> DeleteAsync(Guid workId, Guid mediaId, DateTimeOffset now, bool draftOnly = false,
        CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Match the lock order of source placement before detaching the copy.
        var workspace = await db.Works.Where(g => g.Id == workId && g.RetiredAt == null)
            .Select(g => g.WorkspaceId).SingleOrDefaultAsync(ct);
        if (workspace == null) return MediaChangeOutcome.NotFound;
        await WorkspaceQuotaLock.AcquireAsync(db, workspace, ct);
        var work = await LockWorkAsync(workId, ct);
        if (work is null || work.RetiredAt != null)
            return MediaChangeOutcome.NotFound;
        if (draftOnly && work.IsPublished)
            return MediaChangeOutcome.PublishRequired;
        if (work.HiddenAt != null)
            return MediaChangeOutcome.Hidden;
        var record = await db.WorkMedia.SingleOrDefaultAsync(m =>
            m.Id == mediaId && m.WorkId == workId && m.DeletedAt == null, ct);
        if (record is null)
            return MediaChangeOutcome.NotFound;
        // The media id can no longer be selected. Unlink only this copy, leaving sibling placements alone.
        await db.Set<MediaAssetOrigin>().Where(o => o.MediaId == mediaId).ExecuteDeleteAsync(ct);
        record.DeletedAt = now;
        if (record.Status == WorkMediaStatus.Ready)
            await ChangeVisibleMediaAsync(workId, now, ct);
        if (!await TrySaveAsync(ct))
            return MediaChangeOutcome.Conflict;
        await transaction.CommitAsync(ct);
        return MediaChangeOutcome.Changed;
    }

    /// <summary>Visible media changes advance the metadata revision and update the live listing together.</summary>
    private async Task ChangeVisibleMediaAsync(Guid workId, DateTimeOffset now, CancellationToken ct) =>
        await WorkLiveDetails.RefreshListingAsync(db, await db.Works.SingleAsync(g => g.Id == workId, ct), now,
            ct);

    private async Task<bool> TrySaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    internal static IEnumerable<WorkMediaRecord> Ordered(IEnumerable<WorkMediaRecord> records) =>
        records.OrderBy(m => m.Kind == WorkMediaKind.Logo ? 0 : 1).ThenBy(m => m.Position)
            .ThenBy(m => m.CreatedAt).ThenBy(m => m.Id);

    private async Task<List<WorkMediaItem>> ItemsAsync(IQueryable<WorkMediaRecord> query, CancellationToken ct)
    {
        var records = await query.ToListAsync(ct);
        var ids = records.Where(r => r.Status == WorkMediaStatus.Ready).Select(r => r.Id).ToArray();
        var renditions = ids.Length == 0 ? [] : await db.WorkMediaRenditions.AsNoTracking()
            .Where(r => ids.Contains(r.MediaId)).ToListAsync(ct);
        var byMedia = renditions.ToLookup(r => r.MediaId);
        return Ordered(records).Select(record => ToItem(record, byMedia[record.Id]
            .OrderBy(r => r.Name, StringComparer.Ordinal)
            .Select(r => new WorkMediaRendition(r.Name, r.Width, r.Height, r.Bytes, r.Sha256))
            .ToList())).ToList();
    }

    /// <summary>Live images as players see them: their live kind, place and text, in the live order.</summary>
    private async Task<List<WorkMediaItem>> LiveItemsAsync(IQueryable<WorkMediaRecord> query, CancellationToken ct)
    {
        var records = await query.ToListAsync(ct);
        var ids = records.Select(r => r.Id).ToArray();
        var renditions = ids.Length == 0 ? [] : await db.WorkMediaRenditions.AsNoTracking()
            .Where(r => ids.Contains(r.MediaId)).ToListAsync(ct);
        var byMedia = renditions.ToLookup(r => r.MediaId);
        return records
            .OrderBy(m => m.LiveKind == WorkMediaKind.Logo ? 0 : 1).ThenBy(m => m.LivePosition)
            .ThenBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .Select(record => new WorkMediaItem(record.Id, record.WorkId!.Value, record.LiveKind, record.LivePosition,
                record.LiveAltText, record.LiveCaption, WorkMediaStatus.Ready, null, record.SourceFormat,
                record.SourceWidth, record.SourceHeight, record.CreatedAt, byMedia[record.Id]
                    .OrderBy(r => r.Name, StringComparer.Ordinal)
                    .Select(r => new WorkMediaRendition(r.Name, r.Width, r.Height, r.Bytes, r.Sha256))
                    .ToList()))
            .ToList();
    }

    private static WorkMediaItem ToItem(WorkMediaRecord record, IReadOnlyList<WorkMediaRendition> renditions) =>
        new(record.Id, record.WorkId!.Value, record.Kind, record.Position, record.AltText, record.Caption, record.Status,
            record.ErrorCode, record.SourceFormat, record.SourceWidth, record.SourceHeight, record.CreatedAt,
            renditions);
}

/// <summary>What became of a verified upload's commit.</summary>
public enum MediaCommitOutcome
{
    /// <summary>Ready and visible.</summary>
    Committed,
    /// <summary>Deleted or finished meanwhile: nothing may keep its files.</summary>
    Gone,
    /// <summary>Its renditions don't fit under the workspace's <c>retained_bytes_mb</c>; nothing changed.</summary>
    QuotaExceeded,
    /// <summary>A moderator hid it during processing. In particular, a pending logo cannot replace the hidden one.</summary>
    Hidden
}

/// <summary>The processing workers' side of work media: claiming uploads, committing verified renditions,
/// recording failures, and purging tombstones once their files are gone.</summary>
public sealed class WorkMediaPipeline(AyrportDbContext db, FoundingCatalogOptions? founding = null)
{
    /// <summary>A Job ends by itself well within this time.</summary>
    private static readonly TimeSpan StopTime = TimeSpan.FromMinutes(15);

    /// <summary>Takes the oldest pending upload, or one whose processing went stale, and marks it processing.</summary>
    public async Task<WorkMediaRecord?> ClaimNextAsync(DateTimeOffset now, TimeSpan staleAfter, CancellationToken ct)
    {
        var stale = now - staleAfter;
        var media = await db.WorkMedia.Where(m => m.DeletedAt == null &&
                (m.Status == WorkMediaStatus.Pending ||
                 m.Status == WorkMediaStatus.Processing && m.StartedAt < stale))
            .OrderBy(m => m.CreatedAt).FirstOrDefaultAsync(ct);
        if (media is null)
            return null;
        media.Status = WorkMediaStatus.Processing;
        media.StartedAt = now;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            // Another worker took it, or the publisher deleted it.
            db.ChangeTracker.Clear();
            return null;
        }
        return media;
    }

    public async Task<WorkMediaRecord?> GetActiveAsync(Guid mediaId, CancellationToken ct) =>
        await db.WorkMedia.SingleOrDefaultAsync(m => m.Id == mediaId && m.DeletedAt == null &&
            (m.Status == WorkMediaStatus.Pending || m.Status == WorkMediaStatus.Processing), ct);

    public async Task<bool> StartAsync(WorkMediaRecord media, DateTimeOffset now, CancellationToken ct)
    {
        if (media.Status != WorkMediaStatus.Pending)
            return true;
        media.Status = WorkMediaStatus.Processing;
        media.StartedAt = now;
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>Puts an image back in the queue: there is no place for its Job yet, and waiting isn't processing time.</summary>
    public Task RequeueAsync(Guid mediaId, CancellationToken ct) =>
        db.WorkMedia.Where(m => m.Id == mediaId && m.Status == WorkMediaStatus.Processing)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, WorkMediaStatus.Pending)
                .SetProperty(m => m.StartedAt, (DateTimeOffset?)null), ct);

    /// <summary>
    /// The workspace that owns a media item's work, whose limits apply to it. Null for a collection's cover: a person has few of
    /// those, so they count toward no limit.
    /// </summary>
    public Task<string?> WorkspaceOfAsync(Guid mediaId, CancellationToken ct) =>
        db.WorkMedia.Where(m => m.Id == mediaId)
            .Select(m => db.Works.Where(g => g.Id == m.WorkId).Select(g => g.WorkspaceId).FirstOrDefault()).SingleAsync(ct);

    /// <summary>
    /// Makes a verified upload visible: the renditions, <see cref="WorkMediaStatus.Ready"/>, a work's metadata revision
    /// bump, and for a logo or a cover the tombstoning of the one it replaces, all in one
    /// transaction. A work's renditions count toward the workspace's <c>retained_bytes_mb</c>
    /// (<paramref name="retainedLimitMb"/>, null: unlimited), checked under its quota lock as packages are.
    /// </summary>
    public async Task<MediaCommitOutcome> CommitReadyAsync(Guid mediaId, MediaInventory inventory, int? retainedLimitMb,
        DateTimeOffset now, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var media = await db.WorkMedia.SingleOrDefaultAsync(m => m.Id == mediaId && m.DeletedAt == null &&
                m.Status == WorkMediaStatus.Processing, ct);
            if (media is null)
                return MediaCommitOutcome.Gone;
            var work = media.CollectionId is null ? await db.Works.SingleAsync(g => g.Id == media.WorkId, ct) : null;
            if (founding?.Allows(media.CreatedBySubject, work?.WorkspaceId) == false)
                return MediaCommitOutcome.Hidden;
            if (work is not null)
            {
                // RefreshListingAsync changes the work's version below, so a
                // moderator's decision at the same time conflicts, and the retry sees it before replacing a logo.
                if (work.RetiredAt != null || work.HiddenAt != null)
                    return MediaCommitOutcome.Hidden;
                await WorkspaceQuotaLock.AcquireAsync(db, work.WorkspaceId, ct);
                if (!await RetainedStorage.FitsAsync(db, work.WorkspaceId, inventory.Renditions.Sum(r => r.Bytes),
                        retainedLimitMb, ct))
                    return MediaCommitOutcome.QuotaExceeded;
            }
            media.Status = WorkMediaStatus.Ready;
            media.ErrorCode = null;
            media.ProcessedAt = now;
            await db.WorkMediaRenditions.Where(r => r.MediaId == mediaId).ExecuteDeleteAsync(ct);
            foreach (var rendition in inventory.Renditions)
                db.WorkMediaRenditions.Add(new WorkMediaRenditionRecord
                {
                    MediaId = mediaId, Name = rendition.Name, Width = rendition.Width,
                    Height = rendition.Height, Bytes = rendition.Bytes, Sha256 = rendition.Sha256
                });
            if (media.Kind is WorkMediaKind.Logo or WorkMediaKind.Cover)
                foreach (var previous in await db.WorkMedia.Where(m => m.WorkId == media.WorkId &&
                             m.CollectionId == media.CollectionId && m.Kind == media.Kind && m.Id != mediaId && m.DeletedAt == null &&
                             m.Status != WorkMediaStatus.Pending && m.Status != WorkMediaStatus.Processing)
                             .ToListAsync(ct))
                    previous.DeletedAt = now;
            if (work is not null)
                await WorkLiveDetails.RefreshListingAsync(db, work, now, ct);
            try
            {
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return MediaCommitOutcome.Committed;
            }
            catch (DbUpdateConcurrencyException) when (attempt < 4)
            {
                // The work or the item changed. Read both again and retry.
            }
        }
    }

    public async Task MarkFailedAsync(Guid mediaId, string code, DateTimeOffset now, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await db.WorkMedia.Where(m => m.Id == mediaId && m.DeletedAt == null &&
                (m.Status == WorkMediaStatus.Pending || m.Status == WorkMediaStatus.Processing))
            .ExecuteUpdateAsync(set => set
                .SetProperty(m => m.Status, WorkMediaStatus.Failed)
                .SetProperty(m => m.ErrorCode, code)
                .SetProperty(m => m.ProcessedAt, now), ct);
    }

    /// <summary>Images that were deleted, or replaced by another upload, while they were processed.</summary>
    public async Task<IReadOnlyList<Guid>> ListDeletedInProcessingAsync(CancellationToken ct) =>
        await db.WorkMedia.AsNoTracking().Where(m => m.DeletedAt != null && m.Status == WorkMediaStatus.Processing)
            .OrderBy(m => m.DeletedAt).Take(50).Select(m => m.Id).ToListAsync(ct);

    /// <summary>The Job of a deleted image is gone, so the image's files can go too.</summary>
    public Task StoppedAsync(Guid mediaId, DateTimeOffset now, CancellationToken ct) =>
        db.WorkMedia.Where(m => m.Id == mediaId && m.DeletedAt != null && m.Status == WorkMediaStatus.Processing)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, WorkMediaStatus.Failed)
                .SetProperty(m => m.ProcessedAt, now), ct);

    /// <summary>
    /// Deleted images whose files can go: not live, or of a retired work (whose images players never see again). One that
    /// was deleted while it was processed waits until its Job is gone, for <see cref="StopTime"/> at most.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ListTombstonesAsync(int take, DateTimeOffset now, CancellationToken ct) =>
        await db.WorkMedia.AsNoTracking().Where(m => m.DeletedAt != null &&
                (m.Status != WorkMediaStatus.Processing || m.DeletedAt < now - StopTime) &&
                (!m.IsLive || db.Works.Any(g => g.Id == m.WorkId && g.RetiredAt != null)))
            .OrderBy(m => m.DeletedAt).Take(take).Select(m => m.Id).ToListAsync(ct);

    /// <summary>
    /// Deletes covers whose collection is gone. Deleting a collection deletes its cover: this finds what an older version left.
    /// </summary>
    public Task<int> DropOrphansAsync(DateTimeOffset now, CancellationToken ct) =>
        CollectionCoverStore.DropAsync(db.WorkMedia.Where(m => m.CollectionId != null &&
            !db.Set<ExhibitionRecord>().Any(c => c.Id == m.CollectionId)), now, ct);

    /// <summary>Removes a tombstoned item's rows once its files are gone.</summary>
    public async Task PurgeAsync(Guid mediaId, CancellationToken ct)
    {
        await db.WorkMediaRenditions.Where(r => r.MediaId == mediaId).ExecuteDeleteAsync(ct);
        await db.WorkMedia.Where(m => m.Id == mediaId && m.DeletedAt != null).ExecuteDeleteAsync(ct);
    }
}
