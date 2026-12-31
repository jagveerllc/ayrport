using Ayrport.Domain.Media;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// One uploaded image of a work, or the cover of a collection. Its bytes never change: replacing an image adds a row.
/// Deleting sets <see cref="DeletedAt"/>, which hides it at once; the cleanup worker then removes its files and the row.
/// </summary>
public sealed class WorkMediaRecord
{
    public Guid Id { get; set; }

    /// <summary>The work it belongs to. Null for a collection's cover.</summary>
    public Guid? WorkId { get; set; }

    /// <summary>
    /// The collection whose cover it is. Not a foreign key: the collection can go at once, and its picture's files after it.
    /// </summary>
    public Guid? CollectionId { get; set; }

    /// <summary>Only for assistant uploads. Keep the origin when an unfinished work is removed.</summary>
    public Guid? PendingVersionId { get; set; }
    public WorkMediaKind Kind { get; set; }
    public int Position { get; set; }
    public required string AltText { get; set; }
    public string? Caption { get; set; }
    public WorkMediaStatus Status { get; set; }
    public string? ErrorCode { get; set; }
    public ImageFormat SourceFormat { get; set; }
    public int SourceWidth { get; set; }
    public int SourceHeight { get; set; }
    public long SourceBytes { get; set; }
    public required string SourceSha256 { get; set; }
    public required string CreatedBySubject { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }

    /// <summary>The trusted worker has removed the source and processing output.</summary>
    public DateTimeOffset? ArtifactsDeletedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>Set for ready images in the player listing. Cleared on deletion or replacement.</summary>
    public bool IsLive { get; set; }
    public WorkMediaKind LiveKind { get; set; }
    public int LivePosition { get; set; }
    public string LiveAltText { get; set; } = "";
    public string? LiveCaption { get; set; }
}

/// <summary>A WebP rendition the trusted worker verified and stored.</summary>
public sealed class WorkMediaRenditionRecord
{
    public Guid MediaId { get; set; }
    public required string Name { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public long Bytes { get; set; }
    public required string Sha256 { get; set; }
}
