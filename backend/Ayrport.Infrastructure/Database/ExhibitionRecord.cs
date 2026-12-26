namespace Ayrport.Infrastructure.Database;

/// <summary>A curated ordering of references. Never snapshot a work's title, media, author or access.</summary>
public sealed class ExhibitionRecord
{
    public Guid Id { get; init; }
    public required string Owner { get; init; }
    public required string Title { get; set; }
    public string Introduction { get; set; } = "";
    public string Visibility { get; set; } = "private";
    public string ItemsJson { get; set; } = "[]";
    public Guid? CoverId { get; set; }
    public long Revision { get; set; }

    /// <summary>When a moderator hid it from everyone but its owner.</summary>
    public DateTimeOffset? HiddenAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class BookmarkRecord
{
    public required string Owner { get; init; }
    public Guid GameId { get; init; }
    public DateTimeOffset SavedAt { get; init; }
}
