using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Application.Access;
using Ayrport.Domain.Access;

namespace Ayrport.Application.Publishing;

/// <summary>
/// A work's row as the studio changes it. Returned for editing by <see cref="IStudioWorkStore"/>: set
/// its properties, then <see cref="Common.IUnitOfWork.SaveAsync"/> writes them, failing with a concurrency conflict
/// when another request changed the row since it was read.
/// </summary>
public interface IEditableWork
{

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
    ContentRating Rating { get; set; }
    Guid Id { get; }
    string WorkspaceId { get; }
    string Slug { get; }
    string Title { get; set; }
    string Description { get; set; }
    WorkAudience Audience { get; set; }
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

    /// <summary>Its input devices' keys (<see cref="WorkFacts.InputDevices"/>), in the list's order.</summary>
    string[] InputDevices { get; set; }

    /// <summary>The publisher's own search words (<see cref="WorkTags"/>).</summary>
    string[] Tags { get; set; }

    /// <summary>The publisher's page for tips or a shop (<see cref="SupportLink"/>); empty for none.</summary>
    string SupportUrl { get; set; }

    /// <summary>The color that its page stands on (<see cref="TitleColor"/>); empty for none.</summary>
    string Color { get; set; }

    /// <summary>The publisher says it plays well on phones (used by catalog filters).</summary>
    bool MobileFriendly { get; set; }

    /// <summary>How the play page frames it (<see cref="WorkDisplayModes"/>).</summary>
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

    /// <summary>Its achievements as edited (<see cref="WorkServices.WorkAchievements"/>, JSON); null for none.</summary>
    string? AchievementsJson { get; set; }

    /// <summary>The achievements players get; null for none.</summary>
    string? LiveAchievementsJson { get; }
}

/// <summary>
/// The catalog and player read one snapshot of the listing, images and achievements. The studio
/// updates this snapshot with the edit, including changes to works that are already public.
/// </summary>
public interface IWorkLiveDetails
{
    /// <summary>
    /// Copies the work's current details and visible images to what players see, in the caller's unit of work: the
    /// copy is saved with the request's other changes by <see cref="Common.IUnitOfWork.SaveAsync"/>.
    /// </summary>
    Task GoLiveAsync(Guid workId, CancellationToken ct = default);
}

/// <summary>A release of a work, as release management and activation read it.</summary>
public interface IEditableRelease
{
    Guid Id { get; }
    Guid WorkId { get; }
    string Sha256 { get; }
    DateTimeOffset CreatedAt { get; }
    bool IsValidated { get; set; }
    string? ArtifactJson => null;

    /// <summary>Discard any inline document along with the release.</summary>
    void Invalidate() => IsValidated = false;

    /// <summary>
    /// When the retention policy's <c>InactiveReleasesDays</c> start counting for this release: when it stopped being
    /// (or was made without being) its work's active one; null while it is active.
    /// </summary>
    DateTimeOffset? InactiveSince { get; set; }

    /// <summary>The publisher's version label (<see cref="ReleaseDetails"/>), or null.</summary>
    string? Version { get; set; }

    /// <summary>The publisher's release notes (<see cref="ReleaseDetails"/>), or null.</summary>
    string? Notes { get; set; }
}

/// <summary>
/// Works' rows for the studio's routes. A retired work (deleted by its publisher, its team or
/// its owner's data deletion, or its workspace retired) is not found: its routes answer 404, as players' do.
/// </summary>
public interface IStudioWorkStore
{
    /// <summary>The work's row, for editing when <paramref name="edit"/>; null when there's none.</summary>
    Task<IEditableWork?> FindAsync(Guid workId, bool edit, CancellationToken ct = default);

    /// <summary>
    /// Include an edited work in the next save's concurrency check even when only its release
    /// changed and the clock returned the previous timestamp.
    /// </summary>
    void Touch(IEditableWork work, DateTimeOffset now);

    /// <summary>
    /// Holds the workspace's quota lock until the current transaction ends, then counts its published works: what
    /// the <c>published_games</c> limit counts.
    /// </summary>
    Task<int> CountPublishedUnderQuotaLockAsync(string workspaceId, CancellationToken ct = default);
}

/// <summary>
/// Current studio listing and active build.
/// </summary>
public sealed record StudioWorkView(Guid Id, string WorkspaceId, string Slug, string Title, string Description,
    WorkAudience Audience, bool IsPublished, bool HasValidatedRelease,
    bool IsHidden, int MetadataRevision, Guid? ActiveReleaseId,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string> Labels,
    string Controls = "", IReadOnlyList<string>? InputDevices = null, bool MobileFriendly = false,
    string DisplayMode = WorkDisplayModes.Wide, int LiveMetadataRevision = 0,
    [property: JsonIgnore] DateTimeOffset UpdatedAt = default,
    IReadOnlyList<string>? Tags = null,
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

    /// <summary>Opaque, work-specific version. Return this unchanged when saving the listing.</summary>
    public string StateToken => WorkExpectation.From(this).Token(Id);

    public static async Task<StudioWorkView> OfAsync(IEditableWork work, IWorkRepository works, CatalogLabels labels,
        CancellationToken ct, CreatorMarket? market = null)
    {
        var access = await works.GetAsync(work.Id, ct);
        return new(work.Id, work.WorkspaceId, work.Slug, work.Title, work.Description, work.Audience,
            work.IsPublished, access?.Access.HasValidatedRelease == true,
            work.IsHidden, work.MetadataRevision, work.ActiveReleaseId, labels.Keep(work.Labels), work.Controls,
            work.InputDevices, work.MobileFriendly, work.DisplayMode, work.LiveMetadataRevision,
            work.UpdatedAt, work.Tags, work.Rating.Suitability, work.Rating.Notes,
            work.SupportUrl, work.Color)
        {
            Paid = work.CreatorSale,
            Price = work.CreatorPrice,
            RemixCredit = work.RemixCredit,
            HasRemixGrant = work.HasRemixGrant,
            CreatorSales = work.RemixCredit is null && market?.Enabled(work.Id) == true,
            StandalonePreviews = work.CreatorSale || market?.OperatorSale(work.Id) == true
        };
    }
}

/// <summary>
/// Optimistic precondition for callers that read a listing before deriving a change from it.
/// Check it on the tracked work, before applying the change. The normal row concurrency check covers
/// changes from this point to the commit.
/// </summary>
public sealed record WorkExpectation(int Revision, int LiveRevision, bool Published, Guid? ActiveReleaseId,
    bool Hidden, string DisplayMode, long UpdatedMicroseconds)
{
    public static WorkExpectation From(StudioWorkView work) =>
        new(work.MetadataRevision, work.LiveMetadataRevision, work.IsPublished, work.ActiveReleaseId,
            work.IsHidden, work.DisplayMode, Microseconds(work.UpdatedAt));

    public static WorkExpectation From(IEditableWork work) =>
        new(work.MetadataRevision, work.LiveMetadataRevision, work.IsPublished, work.ActiveReleaseId,
            work.IsHidden, work.DisplayMode, Microseconds(work.UpdatedAt));

    // Studio and MCP use the same optimistic concurrency token. Never use it as authorization.
    public string Token(Guid id) => Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { id, state = this }, JsonSerializerOptions.Web)));

    // PostgreSQL persists timestamps at microsecond precision.
    private static long Microseconds(DateTimeOffset at) => at.UtcTicks / TimeSpan.TicksPerMicrosecond;

    public bool Matches(IEditableWork work) => this == From(work);
}

/// <summary>Why a studio request was refused. Each has one answer, whichever route refuses.</summary>
public enum StudioOutcome
{
    Ok, NotFound, Forbidden, PublisherOffline, Conflict, AudienceRequired, TeamRequired, ReleaseRequired,
    PublishedWorkLimit, PublicationConflict, Hidden, ReleaseNotFound, ActiveRelease, UploadsUnavailable,
    PackageTooLarge, ZipRequired, EmptyPackage, PublishedWorkEditForbidden, InvalidUploadParts, PartTypeRequired,
    UploadsBusy, UploadInProgress, BoardLimit, DraftNeedsRelease, DraftConflict, TestExpired, StorageFull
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
    /// <see cref="WorkAccess.CanPublish"/> for the work's own workspace, with its current membership and then its
    /// publishing right.
    /// </summary>
    public static async Task<AccessDecision> CanPublishAsync(IWorkspaceMemberships memberships,
        IWorkspaceEntitlements entitlements, TimeProvider clock, string workspaceId, string? subject,
        CancellationToken ct)
    {
        var membership = subject is null ? null : await memberships.GetAsync(workspaceId, subject, ct);
        var entitlement = await entitlements.GetAsync(workspaceId, ct);
        return WorkAccess.CanPublish(workspaceId, subject, membership, entitlement, clock.GetUtcNow());
    }

    /// <summary>An editor (any role but Viewer) of the workspace, now.</summary>
    public static async Task<bool> IsEditorAsync(IWorkspaceMemberships memberships, string workspaceId,
        string? subject, CancellationToken ct) =>
        subject is not null && await memberships.GetAsync(workspaceId, subject, ct) is
            { Role: not WorkspaceRole.Viewer };

    /// <summary>The outcome for a refused <see cref="WorkAccess.CanPublish"/>.</summary>
    public static StudioOutcome Refusal(AccessDecision decision) => decision switch
    {
        AccessDecision.NotFound => StudioOutcome.NotFound,
        AccessDecision.Forbidden => StudioOutcome.Forbidden,
        _ => StudioOutcome.PublisherOffline
    };
}
