using System.Globalization;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Downloads;
using Jagveer.Platform.Runtime.Profiles;
using Ayrport.Domain.Access;
using Ayrport.Application.Publishing;

namespace Ayrport.Application.Access;

/// <summary>Current workspace serving capability. An outage must throw, not return a cached grant.</summary>
public interface IWorkspaceEntitlements
{
    Task<PublishingEntitlement?> GetAsync(string workspaceId, CancellationToken cancellationToken = default);

    async Task<IReadOnlyDictionary<string, PublishingEntitlement?>> GetManyAsync(
        IReadOnlyCollection<string> workspaceIds, CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, PublishingEntitlement?>(StringComparer.Ordinal);
        foreach (var id in workspaceIds.Distinct(StringComparer.Ordinal))
            result[id] = await GetAsync(id, cancellationToken);
        return result;
    }
}

/// <summary>Current membership in the game's owning workspace.</summary>
public interface IWorkspaceMemberships
{
    Task<WorkspaceMembership?> GetAsync(string workspaceId, string subject, CancellationToken cancellationToken = default);
}

/// <summary>
/// The listing players see. <see cref="ReleasedAt"/> is when the active release was made. <see cref="Maker"/> is for the
/// person who asked, so only what checks their access sets it.
/// </summary>
public sealed record GameDetails(GameSnapshot Access, string Slug, string Title, string Description,
    IReadOnlyList<string>? Labels = null, string Controls = "", IReadOnlyList<string>? InputDevices = null,
    bool MobileFriendly = false, string DisplayMode = "wide",
    DateTimeOffset? ReleasedAt = null, string Kind = PublicationKinds.Game, WorkMetadata? Work = null,
    IReadOnlyList<string>? Tags = null, ContentRating? Rating = null,
    string SupportUrl = "", ProfileSummary? Maker = null, string Color = "")
{
    public ContentRating Rating { get; init; } = Rating ?? ContentRating.Everyone;

    /// <summary>What it costs and where to buy it, when the person who asked has to. Like <see cref="Maker"/>, only for them.</summary>
    public PartForSale? Purchase { get; init; }
    public PartForSale? Tip { get; init; }
    public TitleBinding? Binding { get; init; }
    public string? RemixCredit { get; init; }
    public ArtifactCard? Artifact { get; init; }
}

/// <summary>Public release metadata only. Routes, capabilities and unapproved previews stay private.</summary>
public sealed record ArtifactCard(string Action, IReadOnlyList<string> Categories)
{
    public static ArtifactCard? From(string? json) =>
        ArtifactProfile.Read(json) is { } profile ? new(profile.Action, profile.Categories) : null;
}

/// <summary>
/// The version label and plain-text notes of the active release. Notes keep their line breaks.
/// </summary>
public sealed record GameReleaseNotes(string? Version, string? Notes);

/// <summary>
/// Where a catalog order continues: after this game. Every order is by <see cref="Score"/>, then <see cref="At"/>, then
/// the game's id, each descending (<see cref="CatalogOrder"/>).
/// </summary>
public sealed record CatalogCursor(long Score, DateTimeOffset At, Guid Id)
{
    /// <summary>The cursor a list answered as text; null for anything else.</summary>
    public static CatalogCursor? Parse(string? value, string? category = null, string? sort = null)
    {
        if (category is not null)
        {
            var prefix = Prefix(category, sort);
            if (value is null || !value.StartsWith(prefix, StringComparison.Ordinal)) return null;
            value = value[prefix.Length..];
        }
        return ParseKey(value);
    }

    // Keep the original key for uncategorized requests. Filtered pages are scoped to a category and order.
    public string Token(string? category, string? sort) =>
        category is null ? ToString() : Prefix(category, sort) + ToString();

    private static string Prefix(string category, string? sort) => $"v3.{category}.{sort ?? CatalogSorts.Popular}.";

    private static CatalogCursor? ParseKey(string? value) =>
        value is { Length: <= 80 } && value.Split('.') is [var score, var at, var id] &&
        long.TryParse(score, NumberStyles.None, CultureInfo.InvariantCulture, out var points) &&
        long.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) &&
        ticks <= DateTimeOffset.MaxValue.UtcTicks && Guid.TryParseExact(id, "N", out var game)
            ? new(points, new DateTimeOffset(ticks, TimeSpan.Zero), game) : null;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Score}.{At.UtcTicks}.{Id:N}");
}

/// <summary>A published public or Team game, in catalog order, with the cursor that continues after it.</summary>
public sealed record CatalogCandidate(GameDetails Game, CatalogCursor Cursor);

/// <summary>The catalog's orders (<c>?sort=</c>).</summary>
public static class CatalogSorts
{
    /// <summary>
    /// Played most this week (the default): the distinct signed-in players of the last seven days (UTC, today included)
    /// plus anonymous plays in that window up to <see cref="AnonymousPlaysCap"/>, then newest first.
    /// </summary>
    public const string Popular = "popular";

    /// <summary>Newest first, by when the game was first published to the catalog.</summary>
    public const string New = "new";

    /// <summary>The newest active release first.</summary>
    public const string Updated = "updated";

    /// <summary>Most liked first, then newest first.</summary>
    public const string Top = "top";

    /// <summary>Anonymous plays count toward a game's week, but at most this many: one client can't buy a ranking.</summary>
    public const int AnonymousPlaysCap = 50;

    /// <summary>The days a week of plays covers, today included.</summary>
    public const int PopularDays = 7;

    public static readonly IReadOnlyList<string> All = [Popular, New, Updated, Top];

    public static bool IsSort(string? sort) => sort is not null && All.Contains(sort, StringComparer.Ordinal);
}

/// <summary>A catalog order and, for <see cref="CatalogSorts.Popular"/>, the first day of its week.</summary>
public sealed record CatalogOrder(string Sort, DateOnly Since)
{
    /// <summary><paramref name="sort"/> (popular when null) with its week ending today.</summary>
    public static CatalogOrder For(string? sort, DateTimeOffset now) => new(sort ?? CatalogSorts.Popular,
        DateOnly.FromDateTime(now.UtcDateTime).AddDays(1 - CatalogSorts.PopularDays));
}

/// <summary>
/// The games like <see cref="GameId"/>: others with the <see cref="Label"/> it has (what players see).
/// </summary>
public sealed record CatalogSimilar(Guid GameId, LabelFilter Label);

/// <summary>
/// A catalog search: every word must appear, in any case, in a title's description or among its names (its title,
/// maker, author, labels, tags and devices, as players see them). With <see cref="Close"/>, a word close
/// to one of the names will do, for typing mistakes. The other filters narrow it further. Up to <see cref="MaxWords"/>
/// distinct words of up to <see cref="MaxWordLength"/> characters; longer words are cut.
/// </summary>
public sealed record CatalogSearch(IReadOnlyList<string> Words, IReadOnlyList<LabelFilter>? Labels = null, bool MobileFriendly = false,
    CatalogSimilar? Similar = null, StoryFilter? Story = null, bool Controller = false,
    bool Close = false, bool IncludeMature = false, bool Featured = false, Guid? Jam = null, string? Category = null)
{
    public const int MaxLength = 100;
    public const int MaxWords = 5;
    public const int MaxWordLength = 40;

    public static IReadOnlyList<string> WordsOf(string? query) =>
        (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(word => word.Length > MaxWordLength ? word[..MaxWordLength] : word)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxWords)
            .ToList();
}

public interface IGameRepository
{
    /// <summary>Immutable discriminator for studio and connector policy, excluding retired works.</summary>
    async Task<string?> GetKindAsync(Guid gameId, CancellationToken cancellationToken) =>
        (await GetAsync(gameId, cancellationToken, current: true))?.Kind;

    /// <summary>
    /// The game with its access snapshot and the details players see, or with <paramref name="current"/> its current
    /// details (what its editors preview). Null for a game that doesn't exist or is retired.
    /// </summary>
    Task<GameDetails?> GetAsync(Guid gameId, CancellationToken cancellationToken = default, bool current = false);

    /// <summary>
    /// Up to <paramref name="take"/> public games in <paramref name="order"/>, after <paramref name="after"/>
    /// (null: from the start). Continuing after a cursor reads only the next rows, where an offset would read every row
    /// before them again. With <paramref name="search"/>, only the games it matches, also by the makers that
    /// <paramref name="viewer"/> sees.
    /// </summary>
    Task<IReadOnlyList<CatalogCandidate>> ListCatalogCandidatesAsync(string? viewer, CatalogOrder order,
        CatalogCursor? after, int take, CatalogSearch? search = null, CancellationToken cancellationToken = default);

    /// <summary>The version label and notes of the game's active release; null when it has neither (or no release).</summary>
    Task<GameReleaseNotes?> GetActiveReleaseNotesAsync(Guid gameId, CancellationToken cancellationToken = default);
}

public interface IPlayGrantRepository
{
    Task<PersonPlayGrant?> GetAsync(Guid gameId, string subject, CancellationToken cancellationToken = default);
}

/// <summary>What was downloaded this month of each workspace's titles. One without downloads isn't in the answer.</summary>
public interface IWorkspaceDeliveryUsage
{
    Task<IReadOnlyDictionary<string, long>> GetManyAsync(IReadOnlyCollection<string> workspaceIds,
        CancellationToken cancellationToken = default);
}

public sealed record GameReadResult(GameDetails? Game, AccessDecision Decision,
    PublishingEntitlement? Entitlement = null)
{
    /// <summary>Who publishes it, when this person may see them.</summary>
    public Maker? Maker { get; init; }

    /// <summary>With <see cref="AccessDecision.TitleOffline"/>, the title: only to say so and suggest others.</summary>
    internal GameDetails? Offline { get; init; }

    /// <summary>
    /// The title, when only a purchase is missing: for its page, its pictures and its price
    /// (<see cref="GameDetails.Purchase"/>). It never opens the title itself, its files or its services.
    /// </summary>
    internal GameDetails? Unbought { get; init; }
}

/// <summary>Private deployments recheck membership, including sessions created before a policy change.</summary>
public interface IPlayerAdmission
{
    Task<bool> AdmittedAsync(string? subject, CancellationToken ct);
}

/// <summary>
/// Which of a creator's offers the answer shows. Accounts prepares one for the person who asks, which costs more than
/// asking whether they bought the title, so a file, a save or a score wants none.
/// </summary>
public enum OfferWanted { None, Sale, SaleOrTip }

/// <summary>Builds a play decision using current state at each request boundary.</summary>
public sealed class GameReadService(
    IGameRepository games,
    IPlayGrantRepository grants,
    IWorkspaceEntitlements entitlements,
    IWorkspaceMemberships memberships,
    IMakers makers,
    TimeProvider clock,
    IWorkspaceDeliveryUsage? deliveryUsage = null,
    StoryOptions? stories = null, INoticeConfirmations? confirmations = null,
    Purchases? purchases = null, IPlayerAdmission? admission = null, CatalogOptions? catalog = null,
    OperatorOptions? operators = null, FoundingCatalogOptions? founding = null, CreatorMarket? market = null)
{
    /// <summary>
    /// Whether this person may open the title now: for its page and pictures, and for the saves, scores and other
    /// services of a game they are playing. They keep working once the workspace has used its month's downloads.
    /// </summary>
    public Task<GameReadResult> ReadAsync(
        Guid gameId, string? subject, bool preview = false, CancellationToken cancellationToken = default,
        string? approvedNotice = null, OfferWanted offer = OfferWanted.None) =>
        ReadCoreAsync(gameId, subject, preview, toPlay: false, cancellationToken, approvedNotice, offer: offer);

    /// <summary>
    /// The same decision for starting to play or read it, which also needs downloads left this month
    /// (<c>monthly_delivery_mb</c>). The files of what is already open are held to it by their own reservation.
    /// </summary>
    public Task<GameReadResult> ReadToPlayAsync(
        Guid gameId, string? subject, bool preview = false, CancellationToken cancellationToken = default,
        string? approvedNotice = null, OfferWanted offer = OfferWanted.None) =>
        ReadCoreAsync(gameId, subject, preview, toPlay: true, cancellationToken, approvedNotice, offer: offer);

    /// <summary>
    /// All the checks but the purchase, for what a title shows before it: its pictures, gamelets and excerpts. The narrow
    /// session of a gamelet or an excerpt can only read its own files when its parent is paid.
    /// </summary>
    internal Task<GameReadResult> ReadSampleAsync(Guid gameId, string? subject, bool preview, bool toPlay,
        CancellationToken ct, string? approvedNotice = null) =>
        ReadCoreAsync(gameId, subject, preview, toPlay, ct, approvedNotice, sample: true);

    internal bool Paid(GameDetails game) => game.Binding?.Sale == true || purchases.Sells(game.Access.Id);

    /// <summary>
    /// Whether a gamelet or an excerpt opens. A standalone one of a paid title does for everyone, with its own files only.
    /// Any other is played from the whole title, which its creator can't sell then, and which the operator
    /// (<c>Commerce:Resources</c>) sells to those who play it.
    /// </summary>
    internal async Task<bool> OpensPartAsync(GameDetails game, bool standalone, string? subject, bool preview,
        CancellationToken ct, string? approvedNotice = null) =>
        standalone || !Paid(game) || game.Binding?.Sale != true &&
            (await ReadAsync(game.Access.Id, subject, preview, ct, approvedNotice)).Game is not null;

    /// <summary>
    /// The title before its content notice is confirmed: to show that notice, or to report it. Never use it to grant a
    /// launch or media.
    /// </summary>
    public Task<GameReadResult> ReadNoticeAsync(Guid gameId, string? subject, CancellationToken ct) =>
        ReadCoreAsync(gameId, subject, preview: false, toPlay: false, ct, null, noticeOnly: true);

    /// <summary>
    /// When this person can play the workspace's titles again, once they have used the month's downloads; null while they
    /// can. The workspace's own members go on to <see cref="DownloadMeter.MemberFactor"/> times the limit.
    /// </summary>
    public async Task<DateTimeOffset?> PlayReturnsAtAsync(PublishingEntitlement? entitlement, string? subject,
        CancellationToken ct)
    {
        if (deliveryUsage is null || entitlement?.DeliveryLimitMb is null) return null;
        var used = (await deliveryUsage.GetManyAsync([entitlement.WorkspaceId], ct)).GetValueOrDefault(entitlement.WorkspaceId);
        if (entitlement.HasDeliveryLeft(used)) return null;
        if (subject is not null && entitlement.HasDeliveryLeft(used, DownloadMeter.MemberFactor) &&
            await memberships.GetAsync(entitlement.WorkspaceId, subject, ct) is not null) return null;
        var now = clock.GetUtcNow();
        return new DateTimeOffset(new DateOnly(now.Year, now.Month, 1).AddMonths(1), TimeOnly.MinValue, TimeSpan.Zero);
    }

    /// <summary>
    /// <see cref="ReadToPlayAsync"/> for each of a player's own titles (a Home row), in order, asking for their publishers'
    /// rights in one call. Stops after <paramref name="wanted"/> playable ones, and with those found so far once
    /// <paramref name="budget"/> has passed: a short row is better than a Home page that waits.
    /// </summary>
    public async Task<IReadOnlyList<GameReadResult>> ReadPlayableAsync(IReadOnlyCollection<Guid> gameIds,
        string subject, int wanted, TimeSpan budget, Func<GameDetails, bool> matches,
        CancellationToken cancellationToken)
    {
        var playable = new List<GameReadResult>();
        using var timer = new CancellationTokenSource(budget, clock);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            var candidates = new List<GameDetails>();
            foreach (var id in gameIds)
                if (await games.GetAsync(id, timeout.Token) is { } game && matches(game))
                    candidates.Add(game);
            if (candidates.Count == 0) return playable;
            var rights = await entitlements.GetManyAsync(
                candidates.Select(game => game.Access.WorkspaceId).Distinct().ToList(), timeout.Token);
            foreach (var candidate in candidates)
            {
                GameReadResult read;
                try
                {
                    read = await ReadCoreAsync(candidate.Access.Id, subject, preview: false, toPlay: true,
                        timeout.Token, approvedNotice: null, rights: rights);
                }
                // Accounts didn't say whether they bought this one. The row goes on without it.
                catch (ProblemException) { continue; }
                if (read.Game is null) continue;
                playable.Add(read);
                if (playable.Count == wanted) break;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        return playable;
    }

    private async Task<GameReadResult> ReadCoreAsync(Guid gameId, string? subject, bool preview, bool toPlay,
        CancellationToken cancellationToken, string? approvedNotice, bool noticeOnly = false,
        IReadOnlyDictionary<string, PublishingEntitlement?>? rights = null, bool sample = false,
        OfferWanted offer = OfferWanted.None)
    {
        if (admission != null && !await admission.AdmittedAsync(subject, cancellationToken))
            return new(null, AccessDecision.NotFound);

        // A preview shows the current details, players the live ones.
        var game = await games.GetAsync(gameId, cancellationToken, current: preview);
        // If commerce configuration conflicts with an accepted grant, neither launch nor checkout is safe.
        if (!preview && game is { RemixCredit: not null } && (game.Binding is not null || purchases.Sells(gameId)))
            return new(null, AccessDecision.NotFound);
        if (game is null || founding?.Serves(game.Access.WorkspaceId) == false || catalog?.Enabled(game.Kind) == false || game.Kind == PublicationKinds.Story &&
            stories?.Reading != true || !PublicationKinds.Valid(game.Kind, game.Work) ||
            !preview && !noticeOnly && game.Rating.NoticeVersion() is { } required &&
            required != approvedNotice && confirmations?.Confirmed(gameId, required, subject) != true)
            return new(null, AccessDecision.NotFound);

        // The rights a caller just read for several games at once; the game may have moved since, so ask again then.
        var entitlement = rights?.TryGetValue(game.Access.WorkspaceId, out var known) == true
            ? known
            : await entitlements.GetAsync(game.Access.WorkspaceId, cancellationToken);
        WorkspaceMembership? membership = null;
        PersonPlayGrant? grant = null;
        // Anyone may play an open game, so its players never cost a membership lookup.
        if (subject is not null && (preview || !game.Access.Audience.IsOpen()))
        {
            membership = await memberships.GetAsync(game.Access.WorkspaceId, subject, cancellationToken);
            if (!preview && game.Access.Audience == GameAudience.People)
                grant = await grants.GetAsync(gameId, subject, cancellationToken);
        }

        var maker = (await makers.FindAsync([game.Access.WorkspaceId], subject, cancellationToken))
            .GetValueOrDefault(game.Access.WorkspaceId);
        game = game with { Maker = maker?.NextTo(game.Access.Audience) };
        var player = new PlayerContext(subject, membership, grant, maker is not null, operators?.IsOperator(subject) == true);
        var decision = GameAccess.CanPlay(game.Access, entitlement, player, clock.GetUtcNow(), preview);
        if (decision == AccessDecision.Allowed && toPlay &&
            await PlayReturnsAtAsync(entitlement, subject, cancellationToken) is not null)
            decision = AccessDecision.DownloadLimit;
        // What everyone could once play is said to be offline, instead of never to have been.
        if (decision is AccessDecision.PublisherOffline or AccessDecision.NotFound &&
            game.Access is { Audience: GameAudience.Public, WasPublic: true, IsHidden: false } &&
            maker is not null && !preview)
            decision = AccessDecision.TitleOffline;
        // An Accounts lookup can open checkout. Only make it after the applicable
        // audience, moderation, publishing and delivery checks have succeeded.
        // Studio preview already requires current editor rights. Every player path, including
        // public launches and subsequent file requests, needs a current buyer grant when mapped.
        // Only the content notice can precede payment. It cannot grant access to the work.
        if (decision == AccessDecision.Allowed && !preview && !noticeOnly && !sample && game.Binding is { } bound)
        {
            // Without an offer this only asks whether a paid title was bought, and nothing about a free one with tips.
            var maySell = (offer == OfferWanted.SaleOrTip || offer == OfferWanted.Sale && bound.Sale) &&
                game.Access.Audience == GameAudience.Public && !game.Access.IsHidden &&
                maker is not null && await PlayReturnsAtAsync(entitlement, subject: null, cancellationToken) is null;
            var price = market is null ? new TitlePrice(bound.Sale ? TitlePrice.Closed : null, null)
                : await market.PriceAsync(bound, subject,
                    maySell && !await market.Bindings.WaitingAsync(bound.Id, cancellationToken), offer == OfferWanted.SaleOrTip,
                    cancellationToken, entitlement);
            // An operator reviews what is sold here, so they open it without buying it.
            game = game with { Purchase = player.IsOperator ? null : price.Purchase, Tip = price.Tip };
            if (game.Purchase is not null)
                return new(null, AccessDecision.NotFound, entitlement) { Maker = maker, Unbought = game };
        }
        if (decision == AccessDecision.Allowed && !preview && !noticeOnly && !sample && !player.IsOperator &&
            !await purchases.HasAsync(gameId, subject, cancellationToken))
            return new(null, AccessDecision.NotFound, entitlement)
            {
                Maker = maker,
                Unbought = game with
                {
                    Purchase = market is null || !await market.OperatorOfferReadyAsync(gameId, this, subject, cancellationToken)
                        ? TitlePrice.Closed : await purchases.FindAsync(gameId, cancellationToken)
                }
            };
        return new(decision == AccessDecision.Allowed ? game : null, decision, entitlement)
        {
            Maker = maker,
            Offline = decision == AccessDecision.TitleOffline ? game : null
        };
    }
}
