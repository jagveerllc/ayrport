using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ayrport.Application.Access;
using Ayrport.Domain.Access;

namespace Ayrport.Application.Publishing;

/// <summary>
/// A work's row as the studio changes it. Returned for editing by <see cref="IStudioWorkStore"/>: set
/// its properties, then <see cref="Common.IUnitOfWork.SaveAsync"/> writes them, failing with a concurrency conflict
/// when another request changed the row since it was read. What its maker says of it is in its versions
/// (<see cref="WorkContents"/>): <see cref="Describe"/> takes it over from one, and nothing else changes it.
/// </summary>
public interface IEditableWork
{
    /// <summary>Credit required by the accepted grant, independent of what the current version says.</summary>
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
    Guid Id { get; }
    string WorkspaceId { get; }
    string Slug { get; }

    /// <summary>The <c>id</c> in its files, by which an upload finds it. Null until its first version.</summary>
    Guid? FileId { get; }
    string Title { get; }
    string Description { get; }
    ContentRating Content { get; }
    string? Color { get; }
    WorkAudience Audience { get; set; }
    bool IsPublished { get; set; }

    /// <summary>A moderator hid it: it stays as its creator left it, but nobody sees it and it can't change.</summary>
    bool IsHidden { get; }
    Guid? ActiveReleaseId { get; set; }

    /// <summary>Goes up with every change of what its page says.</summary>
    int MetadataRevision { get; set; }
    DateTimeOffset UpdatedAt { get; set; }

    /// <summary>What it is sorted by (<see cref="CatalogLabels"/>), in the operator's order.</summary>
    string[] Labels { get; set; }

    /// <summary>The publisher's page for tips or a shop (<see cref="SupportLink"/>); empty for none.</summary>
    string SupportUrl { get; set; }

    /// <summary>Whoever may play it may keep its file.</summary>
    bool Download { get; set; }

    /// <summary>When it was first published to the public catalog: the catalog's "New" order.</summary>
    DateTimeOffset? FirstPublishedAt { get; set; }

    /// <summary>
    /// When its editor last published it; null once they take it offline. A title that isn't published but has this
    /// went offline with its workspace's right to publish (<see cref="RestorePublicationsCommand"/>).
    /// </summary>
    DateTimeOffset? PublishedAt { get; set; }

    /// <summary>Its page, the catalog and its search say from now on what this version says, which must be validated.</summary>
    void Describe(IEditableRelease version);
}

/// <summary>A release of a work, as release management and activation read it.</summary>
public interface IEditableRelease
{
    Guid Id { get; }
    Guid WorkId { get; }

    /// <summary>The version that the file gives itself. A title has each only once.</summary>
    string Version { get; }

    /// <summary>What stands for everything in the version (ID-5), with or without its source part.</summary>
    string Fingerprint { get; }

    /// <summary>The digest of the file as it was uploaded.</summary>
    string Sha256 { get; }

    /// <summary>The size of the file that people download.</summary>
    long PackageBytes { get; }

    /// <summary>The size of the uploaded file when it has a source part and is kept for it; otherwise 0.</summary>
    long SourceBytes { get; }
    DateTimeOffset CreatedAt { get; }
    bool IsValidated { get; }

    /// <summary>What the version says about itself. Null once it was deleted.</summary>
    WorkContents? Contents { get; }

    /// <summary>The digest of the picture that stands for it.</summary>
    string CoverSha256 { get; }

    /// <summary>Its files go, and what it said with them. The version number stays taken.</summary>
    void Invalidate();

    /// <summary>
    /// When the retention policy's <c>InactiveReleasesDays</c> start counting for this release: when it stopped being
    /// (or was made without being) its work's active one; null while it is active.
    /// </summary>
    DateTimeOffset? InactiveSince { get; set; }

    /// <summary>Whether people could ever open it. A version starts as inactive, at the moment when it was made.</summary>
    bool WasLive => InactiveSince is not { } since || since > CreatedAt;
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

/// <summary>A title as its editors see it: what the last or the active version says of it, and what Ayrport keeps.</summary>
public sealed record StudioWorkView(Guid Id, string WorkspaceId, string Slug, Guid? FileId, string Title, string Description,
    ContentRating Content, string? Color, WorkAudience Audience, bool IsPublished, bool HasValidatedRelease,
    bool IsHidden, int MetadataRevision, Guid? ActiveReleaseId,
    [property: JsonConverter(typeof(LabelsJson))] IReadOnlyList<string> Labels, string SupportUrl, bool Download)
{
    public string? RemixCredit { get; init; }
    public bool HasRemixGrant { get; init; }

    /// <summary>It can have a price here.</summary>
    public bool CreatorSales { get; init; }

    /// <summary>Its previews have to name their files, because they are all that people get before they buy it.</summary>
    public bool StandalonePreviews { get; init; }

    /// <summary>A creator sale, independent of the operator's catalog.</summary>
    public bool Paid { get; init; }

    /// <summary>In US cents: what a paid title costs, or the tip that a free one offers. 0 for none.</summary>
    public long Price { get; init; }

    /// <summary>Opaque, work-specific version. Return this unchanged with a change.</summary>
    public required string StateToken { get; init; }

    public static async Task<StudioWorkView> OfAsync(IEditableWork work, IWorkRepository works, CatalogLabels labels,
        CancellationToken ct, CreatorMarket? market = null)
    {
        var access = await works.GetAsync(work.Id, ct);
        return new(work.Id, work.WorkspaceId, work.Slug, work.FileId, work.Title, work.Description, work.Content, work.Color,
            work.Audience, work.IsPublished, access?.Access.HasValidatedRelease == true, work.IsHidden, work.MetadataRevision,
            work.ActiveReleaseId, labels.Keep(work.Labels), work.SupportUrl, work.Download)
        {
            Paid = work.CreatorSale,
            Price = work.CreatorPrice,
            RemixCredit = work.RemixCredit,
            HasRemixGrant = work.HasRemixGrant,
            CreatorSales = work.RemixCredit is null && market?.Enabled(work.Id) == true,
            StandalonePreviews = work.CreatorSale || market?.OperatorSale(work.Id) == true,
            StateToken = StateTokens.Of(work)
        };
    }
}

/// <summary>
/// The state of a title that a caller read before deriving a change from it. Compare it on the tracked row before applying
/// the change: the row's own concurrency check covers what comes after. It is no permission.
/// </summary>
public static class StateTokens
{
    public static string Of(IEditableWork work) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        work.Id, work.MetadataRevision, work.IsPublished, work.ActiveReleaseId, work.IsHidden,
        // PostgreSQL keeps times to the microsecond.
        UpdatedAt = work.UpdatedAt.UtcTicks / TimeSpan.TicksPerMicrosecond
    })));

    public static bool Matches(string? token, IEditableWork work) => token == Of(work);
}

/// <summary>Why a studio request was refused. Each has one answer, whichever route refuses.</summary>
public enum StudioOutcome
{
    Ok, NotFound, Forbidden, PublisherOffline, Conflict, AudienceRequired, TeamRequired, ReleaseRequired,
    PublishedWorkLimit, PublicationConflict, Hidden, ReleaseNotFound, ActiveRelease, UploadsUnavailable,
    PackageTooLarge, PackageTypeRequired, EmptyPackage, PublishedWorkEditForbidden, InvalidUploadParts, PartTypeRequired,
    UploadsBusy, UploadInProgress, DraftNeedsRelease, DraftConflict, StorageFull, AudienceUnknown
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
