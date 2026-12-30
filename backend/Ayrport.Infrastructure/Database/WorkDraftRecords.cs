namespace Ayrport.Infrastructure.Database;

/// <summary>What the editors of a title are writing and no version has yet (<c>Ayrport.Application.Works.WorkDraft</c>).</summary>
public sealed class WorkDraftRecord
{
    public Guid GameId { get; set; }

    /// <summary>JSON as the Studio sent it.</summary>
    public required string Content { get; set; }
    public int Bytes { get; set; }

    /// <summary>The version it started from. It may be deleted since.</summary>
    public Guid? ReleaseId { get; set; }

    /// <summary>The title's release counter when saved. Absent on older drafts.</summary>
    public long? ReleaseRevision { get; set; }

    /// <summary>A new one with every change.</summary>
    public Guid Revision { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A picture or sound that a story's draft uses. Storage has it under its ID.</summary>
public sealed class WorkDraftFileRecord
{
    public Guid Id { get; set; }
    public Guid GameId { get; set; }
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
    public Guid GameId { get; set; }
    public long Revision { get; set; }
}

/// <summary>A frozen draft. The ID is reserved before streaming and only a matching verified release can bind it.</summary>
public sealed class ProjectSourceRecord
{
    public Guid Id { get; set; }
    public Guid GameId { get; set; }
    public Guid Revision { get; set; }
    public long ReleaseRevision { get; set; }
    public Guid? BaseReleaseId { get; set; }
    public required string Content { get; set; }
    public int Bytes { get; set; }
    public required string Compiler { get; set; }
    public required string InputSha256 { get; set; }
    public string? OutputSha256 { get; set; }
    public Guid? ReleaseId { get; set; }
    /// <summary>Until queued. After that the upload's own timeout applies.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }
}

public sealed class ProjectSourceFileRecord
{
    public Guid SourceId { get; set; }
    public Guid FileId { get; set; }
}
