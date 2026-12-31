using Ayrport.Domain.Media;

namespace Ayrport.Application.Media;

public sealed record WorkMediaRendition(string Name, int Width, int Height, long Bytes, string Sha256);

/// <summary>A work image as the studio and the readers see it. Deleted images are never returned.</summary>
public sealed record WorkMediaItem(
    Guid Id, Guid WorkId, WorkMediaKind Kind, int Position, string AltText, string? Caption,
    WorkMediaStatus Status, string? ErrorCode, ImageFormat SourceFormat, int SourceWidth, int SourceHeight,
    DateTimeOffset CreatedAt, IReadOnlyList<WorkMediaRendition> Renditions);

/// <summary>An accepted upload, stored and waiting for the processor.</summary>
public sealed record NewWorkMedia(
    Guid Id, Guid WorkId, WorkMediaKind Kind, string AltText, string? Caption, ImageHeader Header,
    long Bytes, string Sha256, string CreatedBySubject, DateTimeOffset CreatedAt, Guid? PendingVersionId = null,
    string? WorkspaceId = null, Guid[]? AssetVersionIds = null);

public enum MediaAddOutcome { Added, LimitReached, UploadPending, PublishRequired, Hidden, NotFound }

public enum MediaChangeOutcome { Changed, Unchanged, NotFound, Conflict, InvalidOrder, PublishRequired, Hidden }

/// <summary>
/// Work media rows. Every change to what is shown (a <see cref="WorkMediaStatus.Ready"/> item's text, order or existence)
/// bumps the work's metadata revision in the same transaction. The cover comes from the work's file with its text
/// (<see cref="WorkMediaKind.Cover"/>): it is the first of the gallery, and no request changes, moves or deletes it.
/// </summary>
public interface IWorkMediaRepository
{
    Task<IReadOnlyList<WorkMediaItem>> ListAsync(Guid workId, CancellationToken ct = default);

    /// <summary>The images that players see of several works at once, for work pages and catalog cards.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<WorkMediaItem>>> ListShownAsync(
        IReadOnlyCollection<Guid> workIds, CancellationToken ct = default);

    /// <summary>The work's current image, unless deleted.</summary>
    Task<WorkMediaItem?> GetAsync(Guid workId, Guid mediaId, CancellationToken ct = default);

    /// <summary>Adds a pending upload unless the gallery is full or a logo upload is already in flight.</summary>
    Task<(MediaAddOutcome Outcome, WorkMediaItem? Item)> AddPendingAsync(NewWorkMedia media, bool draftOnly,
        CancellationToken ct = default);

    Task<(MediaChangeOutcome Outcome, WorkMediaItem? Item)> UpdateAsync(Guid workId, Guid mediaId,
        WorkMediaKind kind, string altText, string? caption, DateTimeOffset now, bool draftOnly,
        CancellationToken ct = default);

    /// <summary>Orders the gallery; <paramref name="mediaIds"/> must name every gallery item but the cover exactly once.</summary>
    Task<MediaChangeOutcome> ReorderAsync(Guid workId, IReadOnlyList<Guid> mediaIds, DateTimeOffset now, bool draftOnly,
        CancellationToken ct = default);

    /// <summary>Tombstones an item; the cleanup worker removes its files and rows.</summary>
    Task<MediaChangeOutcome> DeleteAsync(Guid workId, Guid mediaId, DateTimeOffset now, bool draftOnly = false,
        CancellationToken ct = default);
}

/// <summary>
/// Where media bytes live: sources for the processor and renditions for the readers. Local storage
/// (Development) and GCS implement it; with storage or processing disabled, nothing can be uploaded or read.
/// </summary>
public interface IWorkMediaStorage
{
    /// <summary>Storage and processing can take uploads (as for work packages).</summary>
    bool CanUpload { get; }

    /// <summary>Renditions can be read.</summary>
    bool CanRead { get; }

    Task SaveSourceAsync(Guid mediaId, ReadOnlyMemory<byte> content, CancellationToken ct = default);

    Task CopyRenditionAsync(Guid mediaId, string rendition, Stream destination, CancellationToken ct = default, bool svg = false);

    /// <summary>Removes everything stored for an item: source, processor output and renditions. Idempotent.</summary>
    Task DeleteAsync(Guid mediaId, CancellationToken ct = default);
}
