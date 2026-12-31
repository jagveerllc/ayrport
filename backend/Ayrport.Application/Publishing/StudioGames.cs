using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Application.Access;
using Ayrport.Domain.Access;

namespace Ayrport.Application.Publishing;

/// <summary>
/// A game's row as the studio changes it. Returned for editing by <see cref="IStudioGameStore"/>: set
/// its properties, then <see cref="Common.IUnitOfWork.SaveAsync"/> writes them, failing with a concurrency conflict
/// when another request changed the row since it was read.
/// </summary>
public interface IEditableGame
{
    string Kind { get; }

    /// <summary>Credit required by the accepted grant, independent of editable credits and the current version.</summary>
    string? RemixCredit { get; }
    bool HasRemixGrant { get; }

    /// <summary>The instance that took a price for it (<see cref="CreatorMarket.Product"/>); null when it never had one.</summary>
    string? CreatorProduct { get; set; }

    /// <summary>Only people who bought it can open it. What they pay is <see cref="CreatorPrice"/>.</summary>
    bool CreatorSale { get; set; }

    /// <summary>It is free, and its page offers a tip of <see cref="CreatorPrice"/>.</summary>
    bool CreatorTips { get; set; }

    /// <summary>In US cents; 0 for a free title without tips.</summary>
    long CreatorPrice { get; set; }
    WorkMetadata? Work { get; set; }
    ContentRating Rating { get; set; }
    Guid Id { get; }
    string WorkspaceId { get; }
    string Slug { get; }
    string Title { get; set; }
    string Description { get; set; }
    GameAudience Audience { get; set; }
    bool IsPublished { get; set; }

    /// <summary>A moderator hid it: it stays as its creator left it, but nobody sees it and it can't change.</summary>
    bool IsHidden { get; }
    Guid? ActiveReleaseId { get; set; }
    int MetadataRevision { get; set; }
    DateTimeOffset UpdatedAt { get; set; }

    /// <summary>What it is sorted by (<see cref="CatalogLabels"/>), in the operator's order.</summary>
    string[] Labels { get; set; }

    /// <summary>Its controls and how to play (plain text).</summary>
    string Controls { get; set; }

    /// <summary>Its input devices' keys (<see cref="GameFacts.InputDevices"/>), in the list's order.</summary>
    string[] InputDevices { get; set; }

    /// <summary>The publisher's own search words (<see cref="GameTags"/>).</summary>
    string[] Tags { get; set; }

    /// <summary>The publisher's page for tips or a shop (<see cref="SupportLink"/>); empty for none.</summary>
    string SupportUrl { get; set; }

    /// <summary>The color that its page stands on (<see cref="TitleColor"/>); empty for none.</summary>
    string Color { get; set; }

    /// <summary>The publisher says it plays well on phones (used by catalog filters).</summary>
    bool MobileFriendly { get; set; }

    /// <summary>How the play page frames it (<see cref="GameDisplayModes"/>).</summary>
    string DisplayMode { get; set; }

    /// <summary>When it was first published to the public catalog: the catalog's "New" order.</summary>
    DateTimeOffset? FirstPublishedAt { get; set; }

    /// <summary>
    /// When its editor last published it; null once they take it offline. A title that isn't published but has this
    /// went offline with its workspace's right to publish (<see cref="RestorePublicationsCommand"/>).
    /// </summary>
    DateTimeOffset? PublishedAt { get; set; }

    /// <summary>
    /// The current listing revision displayed to players.
    /// </summary>
    int LiveMetadataRevision { get; }

    /// <summary>Its achievements as edited (<see cref="GameServices.GameAchievements"/>, JSON); null for none.</summary>
    string? AchievementsJson { get; set; }

    /// <summary>The achievements players get; null for none.</summary>
    string? LiveAchievementsJson { get; }
}

/// <summary>
/// The catalog and player read one snapshot of the listing, images and achievements. The studio
/// updates this snapshot with the edit, including changes to games that are already public.
/// </summary>
public interface IGameLiveDetails
{
    /// <summary>
    /// Copies the game's current details and visible images to what players see, in the caller's unit of work: the
    /// copy is saved with the request's other changes by <see cref="Common.IUnitOfWork.SaveAsync"/>.
    /// </summary>
    Task GoLiveAsync(Guid gameId, CancellationToken ct = default);
}

/// <summary>A release of a game, as release management and activation read it.</summary>
public interface IEditableRelease
{
    Guid Id { get; }
    Guid GameId { get; }
    string Sha256 { get; }
    DateTimeOffset CreatedAt { get; }
    bool IsValidated { get; set; }
    string? ArtifactJson => null;

    /// <summary>Discard any inline document along with the release.</summary>
    void Invalidate() => IsValidated = false;

    /// <summary>
    /// When the retention policy's <c>InactiveReleasesDays</c> start counting for this release: when it stopped being
    /// (or was made without being) its game's active one; null while it is active.
    /// </summary>
    DateTimeOffset? InactiveSince { get; set; }

    /// <summary>The publisher's version label (<see cref="ReleaseDetails"/>), or null.</summary>
    string? Version { get; set; }

    /// <summary>The publisher's release notes (<see cref="ReleaseDetails"/>), or null.</summary>
    string? Notes { get; set; }
}

/// <summary>
/// Games' rows for the studio's routes. A retired game (deleted by its publisher, its team or
/// its owner's data deletion, or its workspace retired) is not found: its routes answer 404, as players' do.
/// </summary>
public interface IStudioGameStore
{
    /// <summary>The game's row, for editing when <paramref name="edit"/>; null when there's none.</summary>
    Task<IEditableGame?> FindAsync(Guid gameId, bool edit, CancellationToken ct = default);

    /// <summary>
    /// Include an edited game in the next save's concurrency check even when only its release
    /// changed and the clock returned the previous timestamp.
    /// </summary>
    void Touch(IEditableGame game, DateTimeOffset now);

    /// <summary>
    /// Holds the workspace's quota lock until the current transaction ends, then counts its published games: what
    /// the <c>published_games</c> limit counts.
    /// </summary>
    Task<int> CountPublishedUnderQuotaLockAsync(string workspaceId, CancellationToken ct = default);
}

/// <summary>
/// Current studio listing and active build.
/// </summary>
public sealed record StudioGameView(Guid Id, string WorkspaceId, string Slug, string Title, string Description,
    GameAudience Audience, bool IsPublished, bool HasValidatedRelease,
    bool IsHidden, int MetadataRevision, Guid? ActiveReleaseId,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string> Labels,
    string Controls = "", IReadOnlyList<string>? InputDevices = null, bool MobileFriendly = false,
    string DisplayMode = GameDisplayModes.Wide, int LiveMetadataRevision = 0,
    [property: JsonIgnore] DateTimeOffset UpdatedAt = default, string Kind = PublicationKinds.Game,
    WorkMetadata? Work = null, IReadOnlyList<string>? Tags = null,
    string Suitability = ContentRating.General, string ContentNotes = "", string SupportUrl = "", string Color = "")
{
    public string? RemixCredit { get; init; }
    public bool HasRemixGrant { get; init; }

    /// <summary>It can have a price here.</summary>
    public bool CreatorSales { get; init; }

    /// <summary>Isolate free previews for both operator-configured and creator sales.</summary>
    public bool StandalonePreviews { get; init; }

    /// <summary>A creator sale, independent of the operator's catalog.</summary>
    public bool Paid { get; init; }

    /// <summary>In US cents: what a paid title costs, or the tip that a free one offers. 0 for none.</summary>
    public long Price { get; init; }

    /// <summary>Opaque, game-specific version. Return this unchanged when saving the listing.</summary>
    public string StateToken => GameExpectation.From(this).Token(Id);

    public static async Task<StudioGameView> OfAsync(IEditableGame game, IGameRepository games, CatalogLabels labels,
        CancellationToken ct, CreatorMarket? market = null)
    {
        var access = await games.GetAsync(game.Id, ct);
        return new(game.Id, game.WorkspaceId, game.Slug, game.Title, game.Description, game.Audience,
            game.IsPublished, access?.Access.HasValidatedRelease == true,
            game.IsHidden, game.MetadataRevision, game.ActiveReleaseId, labels.Keep(game.Kind, game.Labels), game.Controls,
            game.InputDevices, game.MobileFriendly, game.DisplayMode, game.LiveMetadataRevision,
            game.UpdatedAt, game.Kind, game.Work, game.Tags, game.Rating.Suitability, game.Rating.Notes,
            game.SupportUrl, game.Color)
        {
            Paid = game.CreatorSale,
            Price = game.CreatorPrice,
            RemixCredit = game.RemixCredit,
            HasRemixGrant = game.HasRemixGrant,
            CreatorSales = game.RemixCredit is null && market?.Enabled(game.Id) == true,
            StandalonePreviews = game.CreatorSale || market?.OperatorSale(game.Id) == true
        };
    }
}

/// <summary>
/// Optimistic precondition for callers that read a listing before deriving a change from it.
/// Check it on the tracked game, before applying the change. The normal row concurrency check covers
/// changes from this point to the commit.
/// </summary>
public sealed record GameExpectation(int Revision, int LiveRevision, bool Published, Guid? ActiveReleaseId,
    bool Hidden, string DisplayMode, long UpdatedMicroseconds)
{
    public static GameExpectation From(StudioGameView game) =>
        new(game.MetadataRevision, game.LiveMetadataRevision, game.IsPublished, game.ActiveReleaseId,
            game.IsHidden, game.DisplayMode, Microseconds(game.UpdatedAt));

    public static GameExpectation From(IEditableGame game) =>
        new(game.MetadataRevision, game.LiveMetadataRevision, game.IsPublished, game.ActiveReleaseId,
            game.IsHidden, game.DisplayMode, Microseconds(game.UpdatedAt));

    // Studio and MCP use the same optimistic concurrency token. Never use it as authorization.
    public string Token(Guid id) => Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { id, state = this }, JsonSerializerOptions.Web)));

    // PostgreSQL persists timestamps at microsecond precision.
    private static long Microseconds(DateTimeOffset at) => at.UtcTicks / TimeSpan.TicksPerMicrosecond;

    public bool Matches(IEditableGame game) => this == From(game);
}

/// <summary>Why a studio request was refused. Each has one answer, whichever route refuses.</summary>
public enum StudioOutcome
{
    Ok, NotFound, Forbidden, PublisherOffline, Conflict, AudienceRequired, TeamRequired, ReleaseRequired,
    PublishedGameLimit, PublicationConflict, Hidden, ReleaseNotFound, ActiveRelease, UploadsUnavailable,
    PackageTooLarge, ZipRequired, EmptyPackage, PublishedGameEditForbidden, InvalidUploadParts, PartTypeRequired,
    InvalidWork, GeneralOnly, UploadsBusy, UploadInProgress, BoardLimit, DraftNeedsRelease, DraftConflict, TestExpired, StorageFull
}

/// <summary>A studio handler's answer, which the endpoint maps to a response or a problem.</summary>
public sealed record StudioResult<T>(StudioOutcome Outcome, T? Value = default)
{
    public static StudioResult<T> Ok(T value) => new(StudioOutcome.Ok, value);

    public static implicit operator StudioResult<T>(StudioOutcome outcome) => new(outcome);
}

public static class StudioAccess
{
    /// <summary>
    /// <see cref="GameAccess.CanPublish"/> for the game's own workspace, with its current membership and then its
    /// publishing right.
    /// </summary>
    public static async Task<AccessDecision> CanPublishAsync(IWorkspaceMemberships memberships,
        IWorkspaceEntitlements entitlements, TimeProvider clock, string workspaceId, string? subject,
        CancellationToken ct)
    {
        var membership = subject is null ? null : await memberships.GetAsync(workspaceId, subject, ct);
        var entitlement = await entitlements.GetAsync(workspaceId, ct);
        return GameAccess.CanPublish(workspaceId, subject, membership, entitlement, clock.GetUtcNow());
    }

    /// <summary>An editor (any role but Viewer) of the workspace, now.</summary>
    public static async Task<bool> IsEditorAsync(IWorkspaceMemberships memberships, string workspaceId,
        string? subject, CancellationToken ct) =>
        subject is not null && await memberships.GetAsync(workspaceId, subject, ct) is
            { Role: not WorkspaceRole.Viewer };

    /// <summary>The outcome for a refused <see cref="GameAccess.CanPublish"/>.</summary>
    public static StudioOutcome Refusal(AccessDecision decision) => decision switch
    {
        AccessDecision.NotFound => StudioOutcome.NotFound,
        AccessDecision.Forbidden => StudioOutcome.Forbidden,
        _ => StudioOutcome.PublisherOffline
    };
}
