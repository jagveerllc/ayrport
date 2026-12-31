namespace Ayrport.Infrastructure.Database;

/// <summary>What the editors of a title are writing and no version has yet (<c>Ayrport.Application.Works.WorkDraft</c>).</summary>
public sealed class WorkDraftRecord
{
    public Guid WorkId { get; set; }

    /// <summary>JSON as the Studio sent it.</summary>
    public required string Content { get; set; }
    public int Bytes { get; set; }

    /// <summary>The version it started from or became. It may be deleted since.</summary>
    public Guid? ReleaseId { get; set; }

    /// <summary>The title's release counter when saved. Absent on older drafts.</summary>
    public long? ReleaseRevision { get; set; }

    /// <summary>A new one with every change.</summary>
    public Guid Revision { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A picture or sound that a draft uses. Storage has it under its ID.</summary>
public sealed class WorkDraftFileRecord
{
    public Guid Id { get; set; }
    public Guid WorkId { get; set; }
    public required string Sha256 { get; set; }
    public long Bytes { get; set; }

    /// <summary>All of it has arrived.</summary>
    public bool Stored { get; set; }

    /// <summary>When it is removed, unless a draft names it by then. Null while one does.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }
}

/// <summary>Advanced by the database in each release transaction. No row means zero.</summary>
public sealed class ReleaseRevisionRecord
{
    public Guid WorkId { get; set; }
    public long Revision { get; set; }
}
