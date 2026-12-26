using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;

namespace Ayrport.Application.Media;

public sealed record RenditionView(string Url, int Width, int Height, string MediaType = "image/webp",
    bool Animated = false);

/// <summary>
/// A ready image as players get it. <see cref="Public"/> says the URLs need no credentials, so a plain
/// <c>&lt;img&gt;</c> works; otherwise the SPA fetches the bytes with its token.
/// </summary>
public sealed record MediaImageView(Guid Id, string Kind, string AltText, string? Caption, bool Public,
    IReadOnlyDictionary<string, RenditionView> Renditions);

/// <summary>A game's ready media for players: the logo and the ordered gallery.</summary>
public sealed record GameMediaView(MediaImageView? Logo, IReadOnlyList<MediaImageView> Gallery)
{
    public static GameMediaView Empty { get; } = new(null, []);
}

public sealed record StudioMediaView(Guid Id, string Kind, int Position, string AltText, string? Caption,
    DateTimeOffset CreatedAt, GameMediaStatus Status, string? ErrorCode, MediaImageView? Image);

public sealed record MediaLimitsView(long MaxBytes, int MaxGalleryImages, int MaxAltText, int MaxCaption,
    int MaxSide, long MaxPixels, int MinLogoSide, int MinGalleryLongSide, int MinGalleryShortSide,
    int MaxSvgBytes = GameMediaLimits.MaxSvgBytes)
{
    public static MediaLimitsView Current { get; } = new(GameMediaLimits.MaxBytes, GameMediaLimits.MaxGalleryImages,
        GameMediaLimits.MaxAltText, GameMediaLimits.MaxCaption, GameMediaLimits.MaxSide, GameMediaLimits.MaxPixels,
        GameMediaLimits.MinLogoSide, GameMediaLimits.MinGalleryLongSide, GameMediaLimits.MinGalleryShortSide);
}

public sealed record StudioMediaListView(IReadOnlyList<StudioMediaView> Items, MediaLimitsView Limits);

public static class GameMediaViews
{
    public static string PlayerUrl(Guid gameId, Guid mediaId, string rendition, bool preview) =>
        $"/api/games/{gameId}/media/{mediaId}/{rendition}" + (preview ? "?preview=true" : "");

    public static string StudioUrl(string workspaceId, Guid gameId, Guid mediaId, string rendition) =>
        $"/api/workspaces/{Uri.EscapeDataString(workspaceId)}/games/{gameId}/media/{mediaId}/{rendition}";

    public static MediaImageView Image(GameMediaItem item, Func<string, string> url, bool isPublic) =>
        new(item.Id, item.Kind.ToWire(), item.AltText, item.Caption, isPublic,
            item.Renditions.ToDictionary(r => r.Name, r => r.Name == "full"
                ? new RenditionView(url(r.Name), r.Width, r.Height, item.SourceFormat.ContentType(),
                    item.SourceFormat == ImageFormat.SvgAnim)
                : new RenditionView(url(r.Name), r.Width, r.Height)));

    /// <summary>The ready logo and gallery; <paramref name="galleryLimit"/> trims the gallery (the catalog's cover).</summary>
    public static GameMediaView Game(IReadOnlyList<GameMediaItem>? items, Func<GameMediaItem, string, string> url,
        bool isPublic, int? galleryLimit = null)
    {
        if (items is null)
            return GameMediaView.Empty;
        var ready = items.Where(i => i.Status == GameMediaStatus.Ready && i.Renditions.Count > 0).ToList();
        var logo = ready.FirstOrDefault(i => i.Kind == GameMediaKind.Logo);
        var gallery = ready.Where(i => i.Kind != GameMediaKind.Logo).Take(galleryLimit ?? int.MaxValue);
        return new(logo is null ? null : Image(logo, name => url(logo, name), isPublic),
            gallery.Select(i => Image(i, name => url(i, name), isPublic)).ToList());
    }

    /// <summary>
    /// The studio's view. The images of a title that a moderator hid carry no URLs.
    /// </summary>
    public static StudioMediaView Studio(GameMediaItem item, string workspaceId, bool hidden) =>
        new(item.Id, item.Kind.ToWire(), item.Position, item.AltText, item.Caption, item.CreatedAt, item.Status,
            item.ErrorCode,
            item.Status == GameMediaStatus.Ready && !hidden && item.Renditions.Count > 0
                ? Image(item, name => StudioUrl(workspaceId, item.GameId, item.Id, name), isPublic: false)
                : null);
}

/// <summary>Who may see media bytes, and how they may be cached.</summary>
public static class GameMediaAccess
{
    public const int PublicMaxAgeSeconds = 300;

    /// <summary>
    /// Anyone may play it now, or could once they bought it: the bytes need no credentials and may be cached publicly.
    /// </summary>
    public static bool IsPublic(GameReadResult read, DateTimeOffset now) =>
        (read.Game ?? read.Unbought) is { Access.Audience: GameAudience.Public } game &&
        GameAccess.CanPlay(game.Access, read.Entitlement,
            new PlayerContext(null, null, null, SeesMaker: read.Maker?.ForEveryone == true), now) == AccessDecision.Allowed;

    /// <summary>Five minutes, but never past the end of the publisher's right to publish, when it has one.</summary>
    public static int PublicMaxAge(PublishingEntitlement entitlement, DateTimeOffset now) =>
        entitlement.PaidThrough is { } end
            ? (int)Math.Clamp(Math.Floor((end - now).TotalSeconds), 0, PublicMaxAgeSeconds)
            : PublicMaxAgeSeconds;
}

/// <summary>The text rules for alt text and captions.</summary>
public static class MediaText
{
    public static bool IsAltText(string? value) =>
        value?.Trim() is { Length: > 0 and <= GameMediaLimits.MaxAltText } text && IsPlain(text);

    public static bool IsCaption(string? value) =>
        value is null || value.Trim() is { Length: <= GameMediaLimits.MaxCaption } text && IsPlain(text);

    public static string? Caption(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>No control characters and no bidirectional embeddings, overrides or isolates (text spoofing).</summary>
    public static bool IsPlain(string value) => !value.Any(c =>
        char.IsControl(c) || c is >= '‪' and <= '‮' or >= '⁦' and <= '⁩');

    public static readonly string AltTextRule =
        $"Alt text is required: 1 to {GameMediaLimits.MaxAltText} characters, without control characters.";

    public static readonly string CaptionRule =
        $"A caption has at most {GameMediaLimits.MaxCaption} characters, without control characters.";
}

public enum MediaOutcome
{
    Ok, NotFound, Forbidden, PublisherOffline, Unavailable, Hidden, LimitReached, UploadPending, Conflict,
    InvalidOrder, Invalid, Rejected, PublishRequired
}

/// <summary>A media handler's answer, which the endpoint maps to a response or a problem code.</summary>
public sealed record MediaResult<T>(MediaOutcome Outcome, T? Value = default, string? Code = null,
    string? Message = null)
{
    public static MediaResult<T> Ok(T value) => new(MediaOutcome.Ok, value);

    public static implicit operator MediaResult<T>(MediaOutcome outcome) => new(outcome);
}

/// <summary>The studio's access to a game's media, as for its other studio routes.</summary>
public static class StudioMediaAccess
{
    /// <summary>A non-Viewer member of the owning workspace; no publishing plan needed (as for removing a release).</summary>
    public static async Task<GameDetails?> ReadableAsync(IGameRepository games, IWorkspaceMemberships memberships,
        string? subject, string workspaceId, Guid gameId, CancellationToken ct)
    {
        var game = await games.GetAsync(gameId, ct);
        return game is not null && game.Access.WorkspaceId == workspaceId &&
            await StudioAccess.IsEditorAsync(memberships, workspaceId, subject, ct) ? game : null;
    }

    /// <summary>Publishing rights in the owning workspace now (<see cref="GameAccess.CanPublish"/>).</summary>
    public static async Task<(MediaOutcome Outcome, GameDetails? Game)> EditableAsync(IGameRepository games,
        IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, TimeProvider clock,
        string? subject, string workspaceId, Guid gameId, bool draftOnly, StoryOptions? stories,
        CancellationToken ct)
    {
        var game = await games.GetAsync(gameId, ct);
        if (game is null || game.Access.WorkspaceId != workspaceId || subject is null ||
            game.Kind == PublicationKinds.Story && stories?.Uploads != true)
            return (MediaOutcome.NotFound, null);
        return await StudioAccess.CanPublishAsync(memberships, entitlements, clock, workspaceId, subject, ct) switch
        {
            AccessDecision.Allowed when draftOnly && game.Access.IsPublished => (MediaOutcome.PublishRequired, null),
            AccessDecision.Allowed when game.Access.IsHidden => (MediaOutcome.Hidden, null),
            AccessDecision.Allowed => (MediaOutcome.Ok, game),
            AccessDecision.Forbidden => (MediaOutcome.Forbidden, null),
            AccessDecision.PublisherOffline => (MediaOutcome.PublisherOffline, null),
            _ => (MediaOutcome.NotFound, null)
        };
    }
}
