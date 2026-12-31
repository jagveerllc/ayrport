using Ayrport.Application.Publishing;
using Ayrport.Application.Sharing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;

namespace Ayrport.Infrastructure.Database;

public sealed class GameRecord : IEditableGame
{
    public string Kind { get; init; } = PublicationKinds.Game;
    public WorkMetadata? Work { get; set; }
    public WorkMetadata? LiveWork { get; set; }

    // StudioGameStore reads these from the grant records. Never write them back with listing changes.
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string? RemixCredit { get; internal set; }
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public bool HasRemixGrant { get; internal set; }

    public string Suitability { get; set; } = ContentRating.General;
    public string ContentNotes { get; set; } = "";
    public string LiveSuitability { get; set; } = ContentRating.General;
    public string LiveContentNotes { get; set; } = "";

    public ContentRating Rating
    {
        get => new(Suitability, ContentNotes);
        set => (Suitability, ContentNotes) = (value.Suitability, value.Notes);
    }

    public string SupportUrl { get; set; } = "";
    public string LiveSupportUrl { get; set; } = "";
    public string Color { get; set; } = "";
    public string LiveColor { get; set; } = "";

    public Guid Id { get; set; }
    public required string WorkspaceId { get; set; }
    public required string Slug { get; set; }
    public required string Title { get; set; }
    public required string Description { get; set; }
    public GameAudience Audience { get; set; } = GameAudience.Private;
    public bool IsPublished { get; set; }
    public Guid? ActiveReleaseId { get; set; }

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

    /// <summary>What it is sorted by (<see cref="CatalogLabels"/>), in the operator's order.</summary>
    public string[] Labels { get; set; } = [];

    public string Controls { get; set; } = "";
    public string[] InputDevices { get; set; } = [];
    public string[] Tags { get; set; } = [];
    public bool MobileFriendly { get; set; }
    public string DisplayMode { get; set; } = GameDisplayModes.Wide;
    public DateTimeOffset? FirstPublishedAt { get; set; }

    /// <summary>When its editor last published it; null once they take it offline.</summary>
    public DateTimeOffset? PublishedAt { get; set; }

    /// <summary>
    /// What players see (<c>IGameLiveDetails</c>): the details of <see cref="LiveMetadataRevision"/>, copied from the
    /// current ones when they go live. Players, the catalog and its search read only these.
    /// </summary>
    public int LiveMetadataRevision { get; set; } = 1;
    public string LiveTitle { get; set; } = "";
    public string LiveDescription { get; set; } = "";
    public string[] LiveLabels { get; set; } = [];
    public string LiveControls { get; set; } = "";
    public string[] LiveInputDevices { get; set; } = [];
    public string[] LiveTags { get; set; } = [];

    /// <summary>What the catalog's search reads besides the description (<see cref="CatalogNames"/>).</summary>
    public string LiveNames { get; set; } = "";
    public bool LiveMobileFriendly { get; set; }

    /// <summary>Its achievements as the studio edits them (<c>GameAchievements</c>, JSON); null for none.</summary>
    public string? AchievementsJson { get; set; }

    /// <summary>The achievements players get (<c>IGameLiveDetails</c>): copied from the edited ones when they go live.</summary>
    public string? LiveAchievementsJson { get; set; }

    /// <summary>Shows players its current details.</summary>
    public void GoLive()
    {
        LiveMetadataRevision = MetadataRevision;
        LiveTitle = Title;
        LiveWork = Work;
        LiveSuitability = Suitability;
        LiveContentNotes = ContentNotes;
        LiveSupportUrl = SupportUrl;
        LiveColor = Color;
        LiveDescription = Description;
        LiveLabels = Labels;
        LiveControls = Controls;
        LiveInputDevices = InputDevices;
        LiveTags = Tags;
        LiveMobileFriendly = MobileFriendly;
        LiveAchievementsJson = AchievementsJson;
        LiveNames = CatalogNames.Of(this);
    }

    /// <summary>
    /// When it was taken down for good (<see cref="GameTakedown"/>): its publisher deleted it, or Accounts deleted its
    /// workspace. It is never served, edited or shared again, and what its publisher made is erased. The row stays for
    /// what belongs to players: their saves show its title.
    /// </summary>
    public DateTimeOffset? RetiredAt { get; set; }
}

public sealed class GameReleaseRecord : IEditableRelease
{
    // Columns of earlier versions, which nothing reads or writes.
    public string? NativeJson { get; set; }
    public long NativeBytes { get; set; }
    public string? StoryManifestJson { get; set; }

    public void Invalidate()
    {
        IsValidated = false;
        ArtifactJson = null;
    }

    /// <summary>Verified release declaration for a web artifact. Never populated from an editable listing or draft.</summary>
    public string? ArtifactJson { get; set; }

    public Guid Id { get; set; }
    public Guid GameId { get; set; }
    public required string Sha256 { get; set; }
    public required string StorageKey { get; set; }
    public bool IsValidated { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ValidatedAt { get; set; }

    /// <summary>
    /// When this validated release became inactive. The retention policy counts from here.
    /// An active release has no expiration.
    /// </summary>
    public DateTimeOffset? InactiveSince { get; set; }

    /// <summary>The publisher's label for it (<see cref="ReleaseDetails.MaxVersion"/>), such as "1.2.0".</summary>
    public string? Version { get; set; }

    /// <summary>What changed in it, plain text with line breaks (<see cref="ReleaseDetails.MaxNotes"/>).</summary>
    public string? Notes { get; set; }
}

public sealed class ReleaseFileRecord
{
    public Guid ReleaseId { get; set; }
    public required string Path { get; set; }
    public long Bytes { get; set; }
    public required string Sha256 { get; set; }

    /// <summary>The size of the file's Brotli copy, when the release has one (served as <c>br</c>).</summary>
    public long? BrotliBytes { get; set; }
}

public enum GameUploadStatus { Pending, Processing, Ready, Failed }

public sealed class GameUploadRecord
{
    public Guid Id { get; set; }
    public Guid GameId { get; set; }
    public required string WorkspaceId { get; set; }
    public required string CreatedBySubject { get; set; }
    public GameUploadStatus Status { get; set; }
    public long ArchiveBytes { get; set; }
    public required string ArchiveSha256 { get; set; }
    public required string ArchivePath { get; set; }
    public Guid? ReleaseId { get; set; }
    public string? ErrorCode { get; set; }

    /// <summary>The path in the package that the error is about, as people read it.</summary>
    public string? ErrorFile { get; set; }

    /// <summary>The requested release contract, checked again after processing the archive.</summary>
    public int? ReleaseSchema { get; set; }

    /// <summary>The version label given with the package, which its release takes.</summary>
    public string? Version { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>
    /// When the processing worker removed the upload's source ZIP and processor output from the upload bucket, once
    /// its result was recorded. Null while they may still be there (and always with local storage, whose cleanup
    /// worker removes the files a day after the result).
    /// </summary>
    public DateTimeOffset? ArtifactsDeletedAt { get; set; }

    /// <summary>Release-bucket copies may exist but have not yet been claimed by a release.</summary>
    public bool ReleaseCopiesPending { get; set; }
}

public sealed class GamePlayGrantRecord
{
    /// <summary>
    /// The share's opaque id, which editors revoke it by. The person's subject is never shown for a share made by
    /// email, so an editor can't learn who an address belongs to.
    /// </summary>
    public Guid Id { get; set; }
    public Guid GameId { get; set; }
    public required string Subject { get; set; }
    /// <summary>Email verified when the grant was created; a display label, never an access key.</summary>
    public required string Email { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}

/// <summary>
/// An invitation to play one game, sent as a link to an email address. Accepting it, signed in with that verified
/// address, creates the person's <see cref="GamePlayGrantRecord"/>. Only the SHA-256 of its token is stored.
/// </summary>
public sealed class GameShareInvitationRecord
{
    public Guid Id { get; set; }
    public Guid GameId { get; set; }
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

public sealed class GameSaveRecord
{
    public Guid GameId { get; set; }
    public required string Subject { get; set; }
    public required string Slot { get; set; }
    public required string DataJson { get; set; }
    public Guid Revision { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class GameSaveMutationRecord
{
    public Guid GameId { get; set; }
    public required string Subject { get; set; }
    public required string RequestKey { get; set; }
    public required string Slot { get; set; }
    public required string DataSha256 { get; set; }
    public required string Precondition { get; set; }
    public Guid Revision { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class GameLaunchRecord
{
    public string? ApprovedNotice { get; set; }
    public Guid? ContinueRevisionId { get; set; }

    public Guid Id { get; set; }
    public Guid GameId { get; set; }
    public Guid ReleaseId { get; set; }
    public string? Subject { get; set; }
    public bool Preview { get; set; }

    public required string TicketHash { get; set; }
    public string? SessionHash { get; set; }
    public DateTimeOffset TicketExpiresAt { get; set; }
    public DateTimeOffset? SessionExpiresAt { get; set; }
    public DateTimeOffset? RedeemedAt { get; set; }

    /// <summary>Set after serving the complete entry document. Needed for an in-game challenge win.</summary>
    public DateTimeOffset? ServedAt { get; set; }
}
