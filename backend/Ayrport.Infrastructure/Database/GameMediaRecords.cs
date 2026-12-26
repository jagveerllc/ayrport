using Ayrport.Domain.Media;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// One uploaded game image. Its bytes never change: replacing an image adds a row. Deleting sets
/// <see cref="DeletedAt"/>, which hides it at once; the cleanup worker then removes its files and the row.
/// </summary>
public sealed class GameMediaRecord
{
    public Guid Id { get; set; }
    public Guid GameId { get; set; }
    /// <summary>Only for assistant uploads. Keep the origin when an unfinished work is removed.</summary>
    public Guid? PendingWorkId { get; set; }
    public GameMediaKind Kind { get; set; }
    public int Position { get; set; }
    public required string AltText { get; set; }
    public string? Caption { get; set; }
    public GameMediaStatus Status { get; set; }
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
    public GameMediaKind LiveKind { get; set; }
    public int LivePosition { get; set; }
    public string LiveAltText { get; set; } = "";
    public string? LiveCaption { get; set; }
}

/// <summary>A WebP rendition the trusted worker verified and stored.</summary>
public sealed class GameMediaRenditionRecord
{
    public Guid MediaId { get; set; }
    public required string Name { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public long Bytes { get; set; }
    public required string Sha256 { get; set; }
}
