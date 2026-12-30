using System.Data;
using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Works;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class GameMediaRepository(AyrportDbContext db) : IGameMediaRepository
{
    public async Task<IReadOnlyList<GameMediaItem>> ListAsync(Guid gameId, CancellationToken ct = default) =>
        await ItemsAsync(db.GameMedia.AsNoTracking().Where(m => m.GameId == gameId && m.DeletedAt == null), ct);

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<GameMediaItem>>> ListReadyAsync(
        IReadOnlyCollection<Guid> gameIds, CancellationToken ct = default)
    {
        var ids = gameIds.Distinct().ToArray();
        var items = ids.Length == 0 ? [] : await ItemsAsync(db.GameMedia.AsNoTracking().Where(m =>
            ids.Contains(m.GameId!.Value) && m.DeletedAt == null && m.Status == GameMediaStatus.Ready), ct);
        return ids.ToDictionary(id => id,
            id => (IReadOnlyList<GameMediaItem>)items.Where(item => item.GameId == id).ToList());
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<GameMediaItem>>> ListLiveAsync(
        IReadOnlyCollection<Guid> gameIds, CancellationToken ct = default)
    {
        var ids = gameIds.Distinct().ToArray();
        var items = ids.Length == 0 ? [] : await LiveItemsAsync(db.GameMedia.AsNoTracking().Where(m =>
            ids.Contains(m.GameId!.Value) && m.IsLive), ct);
        return ids.ToDictionary(id => id,
            id => (IReadOnlyList<GameMediaItem>)items.Where(item => item.GameId == id).ToList());
    }

    public async Task<GameMediaItem?> GetAsync(Guid gameId, Guid mediaId, CancellationToken ct = default) =>
        (await ItemsAsync(db.GameMedia.AsNoTracking().Where(m =>
            m.Id == mediaId && m.GameId == gameId && m.DeletedAt == null), ct)).SingleOrDefault();

    // Moderation and publication can change after authorization. Lock even when the
    // item isn't ready and its mutation won't advance the game's metadata revision.
    private Task<GameRecord?> LockGameAsync(Guid gameId, CancellationToken ct) =>
        db.Games.FromSqlInterpolated($"SELECT *, xmin FROM \"Games\" WHERE \"Id\" = {gameId} FOR NO KEY UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);

    public async Task<(MediaAddOutcome Outcome, GameMediaItem? Item)> AddPendingAsync(NewGameMedia media, bool draftOnly,
        CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        Guid[] sources = [.. (media.AssetVersionIds ?? []).Distinct()];
        if (sources.Length > 0)
        {
            // Same lock order as a source deletion or workspace erasure. A title-local copy cannot
            // acquire a pin on another workspace, a pending upload, or an already deleted version.
            if (media.WorkspaceId == null || sources.Length > 256) return (MediaAddOutcome.NotFound, null);
            await WorkspaceQuotaLock.AcquireAsync(db, media.WorkspaceId, ct);
            if (await db.WorkspaceAssets.CountAsync(a => a.WorkspaceId == media.WorkspaceId &&
                    a.ExpiresAt == null && a.Blob.Stored && (a.Kind == "image" || a.Kind == "graphics") &&
                    sources.Contains(a.Id), ct) != sources.Length) return (MediaAddOutcome.NotFound, null);
        }
        // Serializes uploads to one game, so concurrent requests can't both take the last gallery place.
        var key = "ayrport:game-media:" + media.GameId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        var game = await LockGameAsync(media.GameId, ct);
        if (game is null || game.RetiredAt != null || media.WorkspaceId != null && game.WorkspaceId != media.WorkspaceId)
            return (MediaAddOutcome.NotFound, null);
        if (draftOnly && game.IsPublished)
            return (MediaAddOutcome.PublishRequired, null);
        if (game.HiddenAt != null)
            return (MediaAddOutcome.Hidden, null);
        var live = db.GameMedia.Where(m => m.GameId == media.GameId && m.DeletedAt == null);
        var position = 0;
        if (media.Kind == GameMediaKind.Logo)
        {
            if (await live.AnyAsync(m => m.Kind == GameMediaKind.Logo &&
                    (m.Status == GameMediaStatus.Pending || m.Status == GameMediaStatus.Processing), ct))
                return (MediaAddOutcome.UploadPending, null);
        }
        else
        {
            var gallery = live.Where(m => m.Kind != GameMediaKind.Logo);
            if (await gallery.CountAsync(m => m.Status != GameMediaStatus.Failed, ct) >=
                GameMediaLimits.MaxUploads(game.Kind))
                return (MediaAddOutcome.LimitReached, null);
            position = (await gallery.MaxAsync(m => (int?)m.Position, ct) ?? -1) + 1;
        }
        var record = new GameMediaRecord
        {
            Id = media.Id, GameId = media.GameId, PendingWorkId = media.PendingWorkId, Kind = media.Kind, Position = position,
            AltText = media.AltText, Caption = media.Caption, Status = GameMediaStatus.Pending,
            SourceFormat = media.Header.Format, SourceWidth = media.Header.Width,
            SourceHeight = media.Header.Height, SourceBytes = media.Bytes, SourceSha256 = media.Sha256,
            CreatedBySubject = media.CreatedBySubject, CreatedAt = media.CreatedAt
        };
        db.GameMedia.Add(record);
        foreach (var source in sources)
            db.Set<MediaAssetOrigin>().Add(new MediaAssetOrigin { MediaId = record.Id, VersionId = source });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (MediaAddOutcome.Added, ToItem(record, []));
    }

    public async Task<(MediaChangeOutcome Outcome, GameMediaItem? Item)> UpdateAsync(Guid gameId, Guid mediaId,
        GameMediaKind kind, string altText, string? caption, DateTimeOffset now, bool draftOnly,
        CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var game = await LockGameAsync(gameId, ct);
        if (game is null || game.RetiredAt != null)
            return (MediaChangeOutcome.NotFound, null);
        if (draftOnly && game.IsPublished)
            return (MediaChangeOutcome.PublishRequired, null);
        if (game.HiddenAt != null)
            return (MediaChangeOutcome.Hidden, null);
        var record = await db.GameMedia.SingleOrDefaultAsync(m =>
            m.Id == mediaId && m.GameId == gameId && m.DeletedAt == null, ct);
        if (record is null)
            return (MediaChangeOutcome.NotFound, null);
        if (record.Kind == kind && record.AltText == altText && record.Caption == caption)
            return (MediaChangeOutcome.Unchanged, await GetAsync(gameId, mediaId, ct));
        record.Kind = kind;
        record.AltText = altText;
        record.Caption = caption;
        if (record.Status == GameMediaStatus.Ready)
            await ChangeVisibleMediaAsync(gameId, now, ct);
        if (!await TrySaveAsync(ct))
            return (MediaChangeOutcome.Conflict, null);
        await transaction.CommitAsync(ct);
        return (MediaChangeOutcome.Changed, await GetAsync(gameId, mediaId, ct));
    }

    public async Task<MediaChangeOutcome> ReorderAsync(Guid gameId, IReadOnlyList<Guid> mediaIds,
        DateTimeOffset now, bool draftOnly, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var game = await LockGameAsync(gameId, ct);
        if (game is null || game.RetiredAt != null)
            return MediaChangeOutcome.NotFound;
        if (draftOnly && game.IsPublished)
            return MediaChangeOutcome.PublishRequired;
        if (game.HiddenAt != null)
            return MediaChangeOutcome.Hidden;
        var gallery = await db.GameMedia.Where(m => m.GameId == gameId && m.DeletedAt == null &&
            m.Kind != GameMediaKind.Logo).ToListAsync(ct);
        if (gallery.Count != mediaIds.Count || mediaIds.Distinct().Count() != mediaIds.Count ||
            !gallery.Select(m => m.Id).ToHashSet().SetEquals(mediaIds))
            return MediaChangeOutcome.InvalidOrder;
        var readyBefore = Ordered(gallery).Where(m => m.Status == GameMediaStatus.Ready).Select(m => m.Id).ToList();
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
        var readyAfter = mediaIds.Where(id => byId[id].Status == GameMediaStatus.Ready).ToList();
        if (!readyBefore.SequenceEqual(readyAfter))
            await ChangeVisibleMediaAsync(gameId, now, ct);
        if (!await TrySaveAsync(ct))
            return MediaChangeOutcome.Conflict;
        await transaction.CommitAsync(ct);
        return MediaChangeOutcome.Changed;
    }

    /// <summary>Discard only pictures uploaded through a failed, expired or replaced link.
    /// Normal studio uploads and all saved editions, including rollback versions, stay intact.</summary>
    public async Task<int> DiscardAbandonedAsync(DateTimeOffset now, CancellationToken ct)
    {
        var abandoned = await db.GameMedia.AsNoTracking().Where(m => m.PendingWorkId != null &&
                m.DeletedAt == null && !m.IsLive &&
                !db.PendingWorks.Any(w => w.Id == m.PendingWorkId && w.State != Application.Works.PendingWorkState.Failed) &&
                !db.GameReleases.Any(r => r.GameId == m.GameId && r.IsValidated && r.NativeJson != null &&
                    r.NativeJson.Contains(m.Id.ToString())) &&
                db.Games.Any(g => g.Id == m.GameId && g.HiddenAt == null && g.RetiredAt == null))
            .OrderBy(m => m.CreatedAt).Take(100).Select(m => new { m.Id, GameId = m.GameId!.Value }).ToListAsync(ct);
        var deleted = 0;
        foreach (var picture in abandoned)
        {
            // DeleteAsync locks the title and checks release references again before queuing blob removal.
            if (await DeleteAsync(picture.GameId, picture.Id, now, ct: ct) == MediaChangeOutcome.Changed) deleted++;
        }
        return deleted;
    }

    public async Task<MediaChangeOutcome> DeleteAsync(Guid gameId, Guid mediaId, DateTimeOffset now, bool draftOnly = false,
        CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Acquire locks in the same order as a draft save or edition commit. Nobody can save a
        // reference between our usage check and detaching the copy.
        var workspace = await db.Games.Where(g => g.Id == gameId && g.RetiredAt == null)
            .Select(g => g.WorkspaceId).SingleOrDefaultAsync(ct);
        if (workspace == null) return MediaChangeOutcome.NotFound;
        await WorkspaceQuotaLock.AcquireAsync(db, workspace, ct);
        var game = await LockGameAsync(gameId, ct);
        if (game is null || game.RetiredAt != null)
            return MediaChangeOutcome.NotFound;
        if (draftOnly && game.IsPublished)
            return MediaChangeOutcome.PublishRequired;
        if (game.HiddenAt != null)
            return MediaChangeOutcome.Hidden;
        var record = await db.GameMedia.SingleOrDefaultAsync(m =>
            m.Id == mediaId && m.GameId == gameId && m.DeletedAt == null, ct);
        if (record is null)
            return MediaChangeOutcome.NotFound;
        if (PublicationKinds.IsNative(game.Kind))
        {
            // References live in immutable editions. Removing an asset may not break a rollback.
            var referenced = await db.GameReleases.AsNoTracking().AnyAsync(r => r.GameId == gameId &&
                r.IsValidated && r.NativeJson != null && r.NativeJson.Contains(mediaId.ToString()), ct);
            if (referenced || (await MediaAssetOrigin.DraftsAsync(db, [gameId], ct)).Contains((gameId, mediaId)))
                return MediaChangeOutcome.Conflict;
        }
        // The media id can no longer be selected. Unlink only this copy, leaving sibling placements alone.
        await db.Set<MediaAssetOrigin>().Where(o => o.MediaId == mediaId).ExecuteDeleteAsync(ct);
        record.DeletedAt = now;
        if (record.Status == GameMediaStatus.Ready)
            await ChangeVisibleMediaAsync(gameId, now, ct);
        if (!await TrySaveAsync(ct))
            return MediaChangeOutcome.Conflict;
        await transaction.CommitAsync(ct);
        return MediaChangeOutcome.Changed;
    }

    /// <summary>Visible media changes advance the metadata revision and update the live listing together.</summary>
    private async Task ChangeVisibleMediaAsync(Guid gameId, DateTimeOffset now, CancellationToken ct) =>
        await GameLiveDetails.RefreshListingAsync(db, await db.Games.SingleAsync(g => g.Id == gameId, ct), now,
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

    internal static IEnumerable<GameMediaRecord> Ordered(IEnumerable<GameMediaRecord> records) =>
        records.OrderBy(m => m.Kind == GameMediaKind.Logo ? 0 : 1).ThenBy(m => m.Position)
            .ThenBy(m => m.CreatedAt).ThenBy(m => m.Id);

    private async Task<List<GameMediaItem>> ItemsAsync(IQueryable<GameMediaRecord> query, CancellationToken ct)
    {
        var records = await query.ToListAsync(ct);
        var ids = records.Where(r => r.Status == GameMediaStatus.Ready).Select(r => r.Id).ToArray();
        var renditions = ids.Length == 0 ? [] : await db.GameMediaRenditions.AsNoTracking()
            .Where(r => ids.Contains(r.MediaId)).ToListAsync(ct);
        var byMedia = renditions.ToLookup(r => r.MediaId);
        return Ordered(records).Select(record => ToItem(record, byMedia[record.Id]
            .OrderBy(r => r.Name, StringComparer.Ordinal)
            .Select(r => new GameMediaRendition(r.Name, r.Width, r.Height, r.Bytes, r.Sha256))
            .ToList())).ToList();
    }

    /// <summary>Live images as players see them: their live kind, place and text, in the live order.</summary>
    private async Task<List<GameMediaItem>> LiveItemsAsync(IQueryable<GameMediaRecord> query, CancellationToken ct)
    {
        var records = await query.ToListAsync(ct);
        var ids = records.Select(r => r.Id).ToArray();
        var renditions = ids.Length == 0 ? [] : await db.GameMediaRenditions.AsNoTracking()
            .Where(r => ids.Contains(r.MediaId)).ToListAsync(ct);
        var byMedia = renditions.ToLookup(r => r.MediaId);
        return records
            .OrderBy(m => m.LiveKind == GameMediaKind.Logo ? 0 : 1).ThenBy(m => m.LivePosition)
            .ThenBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .Select(record => new GameMediaItem(record.Id, record.GameId!.Value, record.LiveKind, record.LivePosition,
                record.LiveAltText, record.LiveCaption, GameMediaStatus.Ready, null, record.SourceFormat,
                record.SourceWidth, record.SourceHeight, record.CreatedAt, byMedia[record.Id]
                    .OrderBy(r => r.Name, StringComparer.Ordinal)
                    .Select(r => new GameMediaRendition(r.Name, r.Width, r.Height, r.Bytes, r.Sha256))
                    .ToList()))
            .ToList();
    }

    private static GameMediaItem ToItem(GameMediaRecord record, IReadOnlyList<GameMediaRendition> renditions) =>
        new(record.Id, record.GameId!.Value, record.Kind, record.Position, record.AltText, record.Caption, record.Status,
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

/// <summary>The processing workers' side of game media: claiming uploads, committing verified renditions,
/// recording failures, and purging tombstones once their files are gone.</summary>
public sealed class GameMediaPipeline(AyrportDbContext db, FoundingCatalogOptions? founding = null)
{
    /// <summary>A Job ends by itself well within this time.</summary>
    private static readonly TimeSpan StopTime = TimeSpan.FromMinutes(15);

    /// <summary>Takes the oldest pending upload, or one whose processing went stale, and marks it processing.</summary>
    public async Task<GameMediaRecord?> ClaimNextAsync(DateTimeOffset now, TimeSpan staleAfter, CancellationToken ct)
    {
        var stale = now - staleAfter;
        var media = await db.GameMedia.Where(m => m.DeletedAt == null &&
                (m.Status == GameMediaStatus.Pending ||
                 m.Status == GameMediaStatus.Processing && m.StartedAt < stale))
            .OrderBy(m => m.CreatedAt).FirstOrDefaultAsync(ct);
        if (media is null)
            return null;
        media.Status = GameMediaStatus.Processing;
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

    public async Task<GameMediaRecord?> GetActiveAsync(Guid mediaId, CancellationToken ct) =>
        await db.GameMedia.SingleOrDefaultAsync(m => m.Id == mediaId && m.DeletedAt == null &&
            (m.Status == GameMediaStatus.Pending || m.Status == GameMediaStatus.Processing), ct);

    public async Task<bool> StartAsync(GameMediaRecord media, DateTimeOffset now, CancellationToken ct)
    {
        if (media.Status != GameMediaStatus.Pending)
            return true;
        media.Status = GameMediaStatus.Processing;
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
        db.GameMedia.Where(m => m.Id == mediaId && m.Status == GameMediaStatus.Processing)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, GameMediaStatus.Pending)
                .SetProperty(m => m.StartedAt, (DateTimeOffset?)null), ct);

    /// <summary>
    /// The workspace that owns a media item's game, whose limits apply to it. Null for a collection's cover: a person has few of
    /// those, so they count toward no limit.
    /// </summary>
    public Task<string?> WorkspaceOfAsync(Guid mediaId, CancellationToken ct) =>
        db.GameMedia.Where(m => m.Id == mediaId)
            .Select(m => db.Games.Where(g => g.Id == m.GameId).Select(g => g.WorkspaceId).FirstOrDefault()).SingleAsync(ct);

    /// <summary>
    /// Makes a verified upload visible: the renditions, <see cref="GameMediaStatus.Ready"/>, a game's metadata revision
    /// bump, and for a logo or a cover the tombstoning of the one it replaces, all in one
    /// transaction. A game's renditions count toward the workspace's <c>retained_bytes_mb</c>
    /// (<paramref name="retainedLimitMb"/>, null: unlimited), checked under its quota lock as packages are.
    /// </summary>
    public async Task<MediaCommitOutcome> CommitReadyAsync(Guid mediaId, MediaInventory inventory, int? retainedLimitMb,
        DateTimeOffset now, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var media = await db.GameMedia.SingleOrDefaultAsync(m => m.Id == mediaId && m.DeletedAt == null &&
                m.Status == GameMediaStatus.Processing, ct);
            if (media is null)
                return MediaCommitOutcome.Gone;
            var game = media.CollectionId is null ? await db.Games.SingleAsync(g => g.Id == media.GameId, ct) : null;
            if (founding?.Allows(media.CreatedBySubject, game?.WorkspaceId) == false)
                return MediaCommitOutcome.Hidden;
            if (game is not null)
            {
                // RefreshListingAsync changes the game's version below, so a
                // moderator's decision at the same time conflicts, and the retry sees it before replacing a logo.
                if (game.HiddenAt != null)
                    return MediaCommitOutcome.Hidden;
                await WorkspaceQuotaLock.AcquireAsync(db, game.WorkspaceId, ct);
                if (!await RetainedStorage.FitsAsync(db, game.WorkspaceId, inventory.Renditions.Sum(r => r.Bytes),
                        retainedLimitMb, ct))
                    return MediaCommitOutcome.QuotaExceeded;
            }
            media.Status = GameMediaStatus.Ready;
            media.ErrorCode = null;
            media.ProcessedAt = now;
            await db.GameMediaRenditions.Where(r => r.MediaId == mediaId).ExecuteDeleteAsync(ct);
            foreach (var rendition in inventory.Renditions)
                db.GameMediaRenditions.Add(new GameMediaRenditionRecord
                {
                    MediaId = mediaId, Name = rendition.Name, Width = rendition.Width,
                    Height = rendition.Height, Bytes = rendition.Bytes, Sha256 = rendition.Sha256
                });
            if (media.Kind is GameMediaKind.Logo or GameMediaKind.Cover)
                foreach (var previous in await db.GameMedia.Where(m => m.GameId == media.GameId &&
                             m.CollectionId == media.CollectionId && m.Kind == media.Kind && m.Id != mediaId && m.DeletedAt == null &&
                             m.Status != GameMediaStatus.Pending && m.Status != GameMediaStatus.Processing)
                             .ToListAsync(ct))
                    previous.DeletedAt = now;
            if (game is not null)
                await GameLiveDetails.RefreshListingAsync(db, game, now, ct);
            try
            {
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return MediaCommitOutcome.Committed;
            }
            catch (DbUpdateConcurrencyException) when (attempt < 4)
            {
                // The game or the item changed. Read both again and retry.
            }
        }
    }

    public async Task MarkFailedAsync(Guid mediaId, string code, DateTimeOffset now, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await db.GameMedia.Where(m => m.Id == mediaId && m.DeletedAt == null &&
                (m.Status == GameMediaStatus.Pending || m.Status == GameMediaStatus.Processing))
            .ExecuteUpdateAsync(set => set
                .SetProperty(m => m.Status, GameMediaStatus.Failed)
                .SetProperty(m => m.ErrorCode, code)
                .SetProperty(m => m.ProcessedAt, now), ct);
    }

    /// <summary>Images that were deleted, or replaced by another upload, while they were processed.</summary>
    public async Task<IReadOnlyList<Guid>> ListDeletedInProcessingAsync(CancellationToken ct) =>
        await db.GameMedia.AsNoTracking().Where(m => m.DeletedAt != null && m.Status == GameMediaStatus.Processing)
            .OrderBy(m => m.DeletedAt).Take(50).Select(m => m.Id).ToListAsync(ct);

    /// <summary>The Job of a deleted image is gone, so the image's files can go too.</summary>
    public Task StoppedAsync(Guid mediaId, DateTimeOffset now, CancellationToken ct) =>
        db.GameMedia.Where(m => m.Id == mediaId && m.DeletedAt != null && m.Status == GameMediaStatus.Processing)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, GameMediaStatus.Failed)
                .SetProperty(m => m.ProcessedAt, now), ct);

    /// <summary>
    /// Deleted images whose files can go: not live, or of a retired game (whose images players never see again). One that
    /// was deleted while it was processed waits until its Job is gone, for <see cref="StopTime"/> at most.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ListTombstonesAsync(int take, DateTimeOffset now, CancellationToken ct) =>
        await db.GameMedia.AsNoTracking().Where(m => m.DeletedAt != null &&
                (m.Status != GameMediaStatus.Processing || m.DeletedAt < now - StopTime) &&
                (!m.IsLive || db.Games.Any(g => g.Id == m.GameId && g.RetiredAt != null)))
            .OrderBy(m => m.DeletedAt).Take(take).Select(m => m.Id).ToListAsync(ct);

    /// <summary>
    /// Deletes covers whose collection is gone. Deleting a collection deletes its cover: this finds what an older version left.
    /// </summary>
    public Task<int> DropOrphansAsync(DateTimeOffset now, CancellationToken ct) =>
        CollectionCoverStore.DropAsync(db.GameMedia.Where(m => m.CollectionId != null &&
            !db.Set<ExhibitionRecord>().Any(c => c.Id == m.CollectionId)), now, ct);

    /// <summary>Removes a tombstoned item's rows once its files are gone.</summary>
    public async Task PurgeAsync(Guid mediaId, CancellationToken ct)
    {
        await db.GameMediaRenditions.Where(r => r.MediaId == mediaId).ExecuteDeleteAsync(ct);
        await db.GameMedia.Where(m => m.Id == mediaId && m.DeletedAt != null).ExecuteDeleteAsync(ct);
    }
}
