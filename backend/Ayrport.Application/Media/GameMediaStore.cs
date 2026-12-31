using Ayrport.Domain.Media;

namespace Ayrport.Application.Media;

public sealed record GameMediaRendition(string Name, int Width, int Height, long Bytes, string Sha256);

/// <summary>A game image as the studio and the readers see it. Deleted images are never returned.</summary>
public sealed record GameMediaItem(
    Guid Id, Guid GameId, GameMediaKind Kind, int Position, string AltText, string? Caption,
    GameMediaStatus Status, string? ErrorCode, ImageFormat SourceFormat, int SourceWidth, int SourceHeight,
    DateTimeOffset CreatedAt, IReadOnlyList<GameMediaRendition> Renditions);

/// <summary>An accepted upload, stored and waiting for the processor.</summary>
public sealed record NewGameMedia(
    Guid Id, Guid GameId, GameMediaKind Kind, string AltText, string? Caption, ImageHeader Header,
    long Bytes, string Sha256, string CreatedBySubject, DateTimeOffset CreatedAt, Guid? PendingWorkId = null,
    string? WorkspaceId = null, Guid[]? AssetVersionIds = null);

public enum MediaAddOutcome { Added, LimitReached, UploadPending, PublishRequired, Hidden, NotFound }

public enum MediaChangeOutcome { Changed, Unchanged, NotFound, Conflict, InvalidOrder, PublishRequired, Hidden }

/// <summary>
/// Game media rows. Every change to the visible set (a <see cref="GameMediaStatus.Ready"/> item's text, order or
/// existence) bumps the game's metadata revision in the same transaction, as a title or description change does
///. The live image set changes in that same transaction.
/// </summary>
public interface IGameMediaRepository
{
    Task<IReadOnlyList<GameMediaItem>> ListAsync(Guid gameId, CancellationToken ct = default);

    /// <summary>The current ready images of several games at once, for previews.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<GameMediaItem>>> ListReadyAsync(
        IReadOnlyCollection<Guid> gameIds, CancellationToken ct = default);

    /// <summary>
    /// The images players see of several games at once, with their live kind, place and text: for game pages and
    /// catalog cards.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<GameMediaItem>>> ListLiveAsync(
        IReadOnlyCollection<Guid> gameIds, CancellationToken ct = default);

    /// <summary>One image in the live gallery, for player GET and HEAD requests.</summary>
    Task<GameMediaItem?> GetLiveAsync(Guid gameId, Guid mediaId, CancellationToken ct = default);

    /// <summary>The game's current image, unless deleted.</summary>
    Task<GameMediaItem?> GetAsync(Guid gameId, Guid mediaId, CancellationToken ct = default);

    /// <summary>Adds a pending upload unless the gallery is full or a logo upload is already in flight.</summary>
    Task<(MediaAddOutcome Outcome, GameMediaItem? Item)> AddPendingAsync(NewGameMedia media, bool draftOnly,
        CancellationToken ct = default);

    Task<(MediaChangeOutcome Outcome, GameMediaItem? Item)> UpdateAsync(Guid gameId, Guid mediaId,
        GameMediaKind kind, string altText, string? caption, DateTimeOffset now, bool draftOnly,
        CancellationToken ct = default);

    /// <summary>Orders the gallery; <paramref name="mediaIds"/> must name every gallery item exactly once.</summary>
    Task<MediaChangeOutcome> ReorderAsync(Guid gameId, IReadOnlyList<Guid> mediaIds, DateTimeOffset now, bool draftOnly,
        CancellationToken ct = default);

    /// <summary>Tombstones an item; the cleanup worker removes its files and rows.</summary>
    Task<MediaChangeOutcome> DeleteAsync(Guid gameId, Guid mediaId, DateTimeOffset now, bool draftOnly = false,
        CancellationToken ct = default);
}

/// <summary>
/// Where media bytes live: sources for the processor and renditions for the readers. Local storage
/// (Development) and GCS implement it; with storage or processing disabled, nothing can be uploaded or read.
/// </summary>
public interface IGameMediaStorage
{
    /// <summary>Storage and processing can take uploads (as for game packages).</summary>
    bool CanUpload { get; }

    /// <summary>Renditions can be read.</summary>
    bool CanRead { get; }

    Task SaveSourceAsync(Guid mediaId, ReadOnlyMemory<byte> content, CancellationToken ct = default);

    Task CopyRenditionAsync(Guid mediaId, string rendition, Stream destination, CancellationToken ct = default, bool svg = false);

    /// <summary>Removes everything stored for an item: source, processor output and renditions. Idempotent.</summary>
    Task DeleteAsync(Guid mediaId, CancellationToken ct = default);
}
