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

    /// <summary>The works of <see cref="ItemsJson"/>: what the list of collections looks for.</summary>
    public Guid[] WorkIds { get; set; } = [];

    /// <summary>A column of earlier versions, which nothing reads or writes.</summary>
    public string[] Kinds { get; set; } = [];

    /// <summary>The work whose picture is the cover, when the owner uploaded none.</summary>
    public Guid? CoverId { get; set; }

    /// <summary>What the collection stands on (<see cref="Application.Publishing.TitleColor"/>). Empty for none.</summary>
    public string Color { get; set; } = "";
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

/// <summary>A collection that a person saved, usually somebody else's.</summary>
public sealed class SavedCollectionRecord
{
    public required string Owner { get; init; }
    public Guid CollectionId { get; init; }
    public DateTimeOffset SavedAt { get; init; }
}
