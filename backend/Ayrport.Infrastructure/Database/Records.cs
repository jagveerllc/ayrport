using Ayrport.Application.Publishing;
using Ayrport.Application.Sharing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class WorkRecord : IEditableWork
{
    // StudioWorkStore reads these from the grant records. Never write them back with listing changes.
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string? RemixCredit { get; internal set; }
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool HasRemixGrant { get; internal set; }

    public Guid Id { get; set; }
    public required string WorkspaceId { get; set; }
    public required string Slug { get; set; }

    /// <inheritdoc/>
    public Guid? FileId { get; set; }

    // From here to CoverAlt, what the file says (Describe).
    public required string Title { get; set; }
    public required string Description { get; set; }
    public string? Language { get; set; }

    /// <summary>The names of those who made it, in the file's order.</summary>
    public string[] Creators { get; set; } = [];
    public string? Action { get; set; }
    public string[] Categories { get; set; } = [];
    public string[] Tags { get; set; } = [];
    public string ContentAudience { get; set; } = ContentRating.NotSaid;
    public string[] ContentNotes { get; set; } = [];
    public string Layout { get; set; } = WorkDisplay.AnyLayout;
    public string[] Inputs { get; set; } = [];
    public string? Color { get; set; }

    /// <summary>Its cover among its pictures: the one with these bytes.</summary>
    public string? CoverSha256 { get; set; }
    public string CoverAlt { get; set; } = "";

    /// <summary>What the catalog's search reads besides the description.</summary>
    public string Names { get => CatalogNames.Of(this); private set { } }

    public ContentRating Content => new(ContentAudience, ContentNotes);

    public WorkAudience Audience { get; set; } = WorkAudience.Private;
    public bool IsPublished { get; set; }
    public Guid? ActiveReleaseId { get; set; }

    /// <summary>What it is sorted by (<see cref="CatalogLabels"/>), in the operator's order.</summary>
    public string[] Labels { get; set; } = [];
    public string SupportUrl { get; set; } = "";
    public bool Download { get; set; }

    /// <summary>
    /// When a moderator hid it (Accounts has the queue and decides); null while it isn't hidden. Nothing else changes, so
    /// it comes back as its creator left it.
    /// </summary>
    public DateTimeOffset? HiddenAt { get; set; }
    public bool IsHidden => HiddenAt is not null;

    /// <summary>An operator chose it for the first page (<c>IFeaturedTitles</c>).</summary>
    public bool IsFeatured { get; set; }

    // Only its owner makes a paid title free again: neither a closed offer nor a change of the
    // configuration does. Keep the instance that took the price.
    public string? CreatorProduct { get; set; }
    public bool CreatorSale { get; set; }
    public bool CreatorTips { get; set; }
    public long CreatorPrice { get; set; }
    public int MetadataRevision { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? FirstPublishedAt { get; set; }

    /// <summary>When its editor last published it; null once they take it offline.</summary>
    public DateTimeOffset? PublishedAt { get; set; }

    /// <summary>
    /// When it was taken down for good (<see cref="WorkTakedown"/>): its publisher deleted it, or Accounts deleted its
    /// workspace. It is never served, edited or shared again, and what its publisher made is erased. The row stays for
    /// what belongs to players: their saves show its title.
    /// </summary>
    public DateTimeOffset? RetiredAt { get; set; }

    /// <summary>The row, for editing. Whoever else wants to change it waits until the transaction ends.</summary>
    public static Task<WorkRecord?> LockAsync(AyrportDbContext db, Guid workId, CancellationToken ct) =>
        db.Works.FromSql($"""SELECT *, xmin FROM "Works" WHERE "Id" = {workId} FOR NO KEY UPDATE""").SingleOrDefaultAsync(ct);

    public void Describe(IEditableRelease version)
    {
        var says = version.Contents!;
        FileId ??= says.Id;
        Title = says.Title;
        Description = says.Description;
        Language = says.Language;
        Creators = [.. says.Creators.Select(creator => creator.Name)];
        Action = says.Action;
        Categories = [.. says.Categories ?? []];
        Tags = [.. says.Tags ?? []];
        ContentAudience = says.Content.Audience;
        ContentNotes = [.. says.Content.Notes];
        Layout = says.Display?.Layout ?? WorkDisplay.AnyLayout;
        Inputs = [.. says.Display?.Inputs ?? []];
        Color = says.Color;
        CoverSha256 = version.CoverSha256;
        CoverAlt = says.Cover.Alt;
        MetadataRevision++;
    }
}

public sealed class WorkReleaseRecord : IEditableRelease
{
    private WorkContents? _contents;

    public Guid Id { get; set; }
    public Guid WorkId { get; set; }
    public required string Version { get; set; }
    public required string Fingerprint { get; set; }

    /// <summary>What the file says about the version (<see cref="WorkContents.Keep"/>). Null once it was deleted.</summary>
    public string? ContentsJson { get; set; }
    public required string CoverSha256 { get; set; }
    public required string Sha256 { get; set; }
    public long PackageBytes { get; set; }
    public long SourceBytes { get; set; }
    public required string StorageKey { get; set; }
    public bool IsValidated { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// When this validated release became inactive. The retention policy counts from here.
    /// An active release has no expiration.
    /// </summary>
    public DateTimeOffset? InactiveSince { get; set; }

    public WorkContents? Contents => ContentsJson is { } json ? _contents ??= WorkContents.Read(json) : null;

    public void Invalidate()
    {
        IsValidated = false;
        ContentsJson = null;
    }
}

public sealed class ReleaseFileRecord
{
    public Guid ReleaseId { get; set; }
    public required string Path { get; set; }
    public long Bytes { get; set; }
    public required string Sha256 { get; set; }

    /// <summary>The media type that browsers get.</summary>
    public required string Type { get; set; }

    /// <inheritdoc cref="ReleaseFile.IsOpen"/>
    public bool IsOpen { get; set; }

    /// <summary>The size of the file's Brotli copy, when the release has one (served as <c>br</c>).</summary>
    public long? BrotliBytes { get; set; }
}

public enum WorkUploadStatus { Pending, Processing, Ready, Failed }

public sealed class WorkUploadRecord
{
    public Guid Id { get; set; }

    /// <summary>The title it is for. Null until its file was read, when the upload didn't say.</summary>
    public Guid? WorkId { get; set; }
    public required string WorkspaceId { get; set; }
    public required string CreatedBySubject { get; set; }
    public WorkUploadStatus Status { get; set; }
    public long ArchiveBytes { get; set; }
    public required string ArchiveSha256 { get; set; }
    public required string ArchivePath { get; set; }

    /// <summary>The revision of the title's draft that it was packed from.</summary>
    public Guid? DraftRevision { get; set; }

    /// <summary>The version it became, or that the title had already with the same content.</summary>
    public Guid? ReleaseId { get; set; }
    public string? ErrorCode { get; set; }

    /// <summary>The place in the file that the error is about, as people read it.</summary>
    public string? ErrorPlace { get; set; }

    /// <summary>The rule of the format that it breaks.</summary>
    public string? ErrorRule { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>
    /// When the processing worker removed the upload's file and processor output from the upload bucket, once
    /// its result was recorded. Null while they may still be there (and always with local storage, whose cleanup
    /// worker removes the files a day after the result).
    /// </summary>
    public DateTimeOffset? ArtifactsDeletedAt { get; set; }

    /// <summary>Release-bucket copies may exist but have not yet been claimed by a release.</summary>
    public bool ReleaseCopiesPending { get; set; }
}

public sealed class WorkPlayGrantRecord
{
    /// <summary>
    /// The share's opaque id, which editors revoke it by. The person's subject is never shown for a share made by
    /// email, so an editor can't learn who an address belongs to.
    /// </summary>
    public Guid Id { get; set; }
    public Guid WorkId { get; set; }
    public required string Subject { get; set; }
    /// <summary>Email verified when the grant was created; a display label, never an access key.</summary>
    public required string Email { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}

/// <summary>
/// An invitation to play one work, sent as a link to an email address. Accepting it, signed in with that verified
/// address, creates the person's <see cref="WorkPlayGrantRecord"/>. Only the SHA-256 of its token is stored.
/// </summary>
public sealed class WorkShareInvitationRecord
{
    public Guid Id { get; set; }
    public Guid WorkId { get; set; }
    public required string Email { get; set; }
    public InvitationStatus Status { get; set; }
    public required string TokenHash { get; set; }

    /// <summary>When the play access it grants ends; null for no end.</summary>
    public DateTimeOffset? AccessExpiresAt { get; set; }
    public required string InvitedBySubject { get; set; }
    public string? InvitedByName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>When its addressee asked for a new one, after it expired.</summary>
    public DateTimeOffset? AskedAt { get; set; }
    public DateTimeOffset? RespondedAt { get; set; }
    public string? RespondedBySubject { get; set; }
}

public sealed class WorkSaveRecord
{
    public Guid WorkId { get; set; }
    public required string Subject { get; set; }
    public required string Slot { get; set; }
    public required string DataJson { get; set; }

    /// <summary>From one sequence for all saves, so that a slot never gets a number again that it had before it was emptied.</summary>
    public long Revision { get; set; }

    /// <summary>The revision that this one replaced, by which the same write is known when it comes again.</summary>
    public long? Before { get; set; }

    /// <summary>The version of the work that wrote it.</summary>
    public required string SavedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Somebody opened a work, a chapter, a preview or a version to try. A ticket that works once becomes a session on an address of its
/// own. Only the hashes of both are kept.
/// </summary>
public sealed class WorkLaunchRecord
{
    public Guid Id { get; set; }
    public Guid WorkId { get; set; }
    public Guid ReleaseId { get; set; }
    public string? Subject { get; set; }

    /// <summary>A maker tries it.</summary>
    public bool Test { get; set; }

    /// <summary>The name of the preview that it opened. Null for the whole work.</summary>
    public string? Preview { get; set; }

    /// <summary>The only files that the preview can load. Null for all.</summary>
    public string[]? Files { get; set; }

    /// <summary>The content notice that was confirmed before it started. Null for a title without one.</summary>
    public string? ApprovedNotice { get; set; }
    public required string TicketHash { get; set; }
    public string? SessionHash { get; set; }
    public DateTimeOffset TicketExpiresAt { get; set; }
    public DateTimeOffset? SessionExpiresAt { get; set; }
    public DateTimeOffset? RedeemedAt { get; set; }

    /// <summary>When the person got to it. Later than its start for what was loaded ahead.</summary>
    public DateTimeOffset? ShownAt { get; set; }
}

/// <summary>A file of a version that somebody may fetch for a few minutes. Only the hash of its token is kept.</summary>
public sealed class WorkDownloadRecord
{
    public required string TokenHash { get; set; }
    public Guid WorkId { get; set; }
    public Guid ReleaseId { get; set; }
    public string? Subject { get; set; }
    public bool ForEditors { get; set; }
    public string? ApprovedNotice { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}
