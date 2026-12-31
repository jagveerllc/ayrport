using System.Globalization;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Downloads;
using Jagveer.Platform.Runtime.Profiles;
using Ayrport.Domain.Access;
using Ayrport.Application.Delivery;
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

/// <summary>Current membership in the work's owning workspace.</summary>
public interface IWorkspaceMemberships
{
    Task<WorkspaceMembership?> GetAsync(string workspaceId, string subject, CancellationToken cancellationToken = default);
}

/// <summary>
/// A title as players see it: what its active version says, and what Ayrport adds. <see cref="Maker"/>, <see cref="Purchase"/>
/// and <see cref="Tip"/> are for the person who asked, so only what checks their access sets them.
/// </summary>
public sealed record WorkDetails(WorkSnapshot Access, string Slug, string Title, string Description, ContentRating Content)
{
    /// <summary>The language of its texts.</summary>
    public string? Language { get; init; }
    public IReadOnlyList<string> Labels { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>The names of those who made it, in the file's order.</summary>
    public IReadOnlyList<string> Creators { get; init; } = [];
    public string? Action { get; init; }
    public IReadOnlyList<string> Categories { get; init; } = [];
    public string Layout { get; init; } = WorkDisplay.AnyLayout;
    public IReadOnlyList<string> Inputs { get; init; } = [];
    public string? Color { get; init; }
    public string SupportUrl { get; init; } = "";

    /// <summary>Whoever may play it may keep its file. Never with a title for sale.</summary>
    public bool Download { get; init; }

    /// <summary>When its active release was made.</summary>
    public DateTimeOffset? ReleasedAt { get; init; }

    public ProfileSummary? Maker { get; init; }

    /// <summary>What it costs and where to buy it, when the person who asked has to.</summary>
    public PartForSale? Purchase { get; init; }
    public PartForSale? Tip { get; init; }
    public TitleBinding? Binding { get; init; }
    public string? RemixCredit { get; init; }
}

/// <summary>The version that players get, for the title's page and for what they do with it.</summary>
/// <param name="Bytes">The size of the file that people download.</param>
public sealed record ActiveVersion(Guid Id, WorkContents Contents, string Fingerprint, long Bytes);

/// <summary>
/// Where a catalog order continues: after this work. Every order is by <see cref="Score"/>, then <see cref="At"/>, then
/// the work's id, each descending (<see cref="CatalogOrder"/>).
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
        ticks <= DateTimeOffset.MaxValue.UtcTicks && Guid.TryParseExact(id, "N", out var work)
            ? new(points, new DateTimeOffset(ticks, TimeSpan.Zero), work) : null;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Score}.{At.UtcTicks}.{Id:N}");
}

/// <summary>A published public or Team work, in catalog order, with the cursor that continues after it.</summary>
public sealed record CatalogCandidate(WorkDetails Work, CatalogCursor Cursor);

/// <summary>The catalog's orders (<c>?sort=</c>).</summary>
public static class CatalogSorts
{
    /// <summary>
    /// Played most this week (the default): the distinct signed-in players of the last seven days (UTC, today included)
    /// plus anonymous plays in that window up to <see cref="AnonymousPlaysCap"/>, then newest first.
    /// </summary>
    public const string Popular = "popular";

    /// <summary>Newest first, by when the work was first published to the catalog.</summary>
    public const string New = "new";

    /// <summary>The newest active release first.</summary>
    public const string Updated = "updated";

    /// <summary>Most liked first, then newest first.</summary>
    public const string Top = "top";

    /// <summary>Anonymous plays count toward a work's week, but at most this many: one client can't buy a ranking.</summary>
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
/// The works like <see cref="WorkId"/>: others with the <see cref="Label"/> it has (what players see).
/// </summary>
public sealed record CatalogSimilar(Guid WorkId, LabelFilter Label);

/// <summary>
/// A catalog search: every word must appear, in any case, in a title's description or among its names (its title, those who
/// made it, its maker here, labels, categories, tags and devices). With <see cref="Close"/>, a word close
/// to one of the names will do, for typing mistakes. The other filters narrow it further. Up to <see cref="MaxWords"/>
/// distinct words of up to <see cref="MaxWordLength"/> characters; longer words are cut.
/// </summary>
public sealed record CatalogSearch(IReadOnlyList<string> Words, IReadOnlyList<LabelFilter>? Labels = null, bool Touch = false,
    CatalogSimilar? Similar = null, bool Controller = false,
    bool Close = false, bool IncludeMature = false, bool Featured = false, Guid? Jam = null, string? Category = null,
    bool Following = false)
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

public interface IWorkRepository
{
    /// <summary>The title with its access snapshot. Null for one that doesn't exist or is retired.</summary>
    Task<WorkDetails?> GetAsync(Guid workId, CancellationToken cancellationToken = default);

    /// <summary>The title that this workspace has under this name in its address.</summary>
    Task<Guid?> FindAsync(string workspaceId, string slug, CancellationToken cancellationToken = default);

    /// <summary>
    /// Up to <paramref name="take"/> public works in <paramref name="order"/>, after <paramref name="after"/>
    /// (null: from the start). Continuing after a cursor reads only the next rows, where an offset would read every row
    /// before them again. With <paramref name="search"/>, only the works it matches, also by the makers that
    /// <paramref name="viewer"/> sees.
    /// </summary>
    Task<IReadOnlyList<CatalogCandidate>> ListCatalogCandidatesAsync(string? viewer, CatalogOrder order,
        CatalogCursor? after, int take, CatalogSearch? search = null, CancellationToken cancellationToken = default);

    /// <summary>The title's active version; null when it has none.</summary>
    Task<ActiveVersion?> GetActiveAsync(Guid workId, CancellationToken cancellationToken = default);
}

public interface IPlayGrantRepository
{
    Task<PersonPlayGrant?> GetAsync(Guid workId, string subject, CancellationToken cancellationToken = default);
}

/// <summary>What was downloaded this month of each workspace's titles. One without downloads isn't in the answer.</summary>
public interface IWorkspaceDeliveryUsage
{
    Task<IReadOnlyDictionary<string, long>> GetManyAsync(IReadOnlyCollection<string> workspaceIds,
        CancellationToken cancellationToken = default);
}

public sealed record WorkReadResult(WorkDetails? Work, AccessDecision Decision,
    PublishingEntitlement? Entitlement = null)
{
    /// <summary>Who publishes it, when this person may see them.</summary>
    public Maker? Maker { get; init; }

    /// <summary>With <see cref="AccessDecision.TitleOffline"/>, the title: only to say so and suggest others.</summary>
    internal WorkDetails? Offline { get; init; }

    /// <summary>
    /// The title, when only a purchase is missing: for its page, its pictures and its price
    /// (<see cref="WorkDetails.Purchase"/>). It never opens the title itself, its files or its services.
    /// </summary>
    internal WorkDetails? Unbought { get; init; }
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
public sealed class WorkReadService(
    IWorkRepository works,
    IPlayGrantRepository grants,
    IWorkspaceEntitlements entitlements,
    IWorkspaceMemberships memberships,
    IMakers makers,
    TimeProvider clock,
    IWorkspaceDeliveryUsage? deliveryUsage = null,
    INoticeConfirmations? confirmations = null,
    Purchases? purchases = null, IPlayerAdmission? admission = null,
    OperatorOptions? operators = null, FoundingCatalogOptions? founding = null, CreatorMarket? market = null)
{
    /// <summary>
    /// Whether this person may open the title now: for its page and pictures, and for the saves, scores and other
    /// services of a work they are playing. They keep working once the workspace has used its month's downloads.
    /// </summary>
    public Task<WorkReadResult> ReadAsync(
        Guid workId, string? subject, bool preview = false, CancellationToken cancellationToken = default,
        string? approvedNotice = null, OfferWanted offer = OfferWanted.None) =>
        ReadCoreAsync(workId, subject, preview, toPlay: false, cancellationToken, approvedNotice, offer: offer);

    /// <summary>
    /// The same decision for starting to play or read it, which also needs downloads left this month
    /// (<c>monthly_delivery_mb</c>). The files of what is already open are held to it by their own reservation.
    /// </summary>
    public Task<WorkReadResult> ReadToPlayAsync(
        Guid workId, string? subject, bool preview = false, CancellationToken cancellationToken = default,
        string? approvedNotice = null, OfferWanted offer = OfferWanted.None) =>
        ReadCoreAsync(workId, subject, preview, toPlay: true, cancellationToken, approvedNotice, offer: offer);

    /// <summary>
    /// All the checks but the purchase, for what a title shows before it: its pictures and previews. Whoever opens a preview also asks
    /// <see cref="OpensPreviewsAsync"/>.
    /// </summary>
    internal Task<WorkReadResult> ReadSampleAsync(Guid workId, string? subject, bool preview, bool toPlay,
        CancellationToken ct, string? approvedNotice = null) =>
        ReadCoreAsync(workId, subject, preview, toPlay, ct, approvedNotice, sample: true);

    /// <summary>
    /// The decision again for what was already started, at each request for its files.
    /// </summary>
    internal async Task<WorkReadResult> ReadLaunchedAsync(LaunchRow launch, CancellationToken ct)
    {
        if (launch.Preview is null) return await ReadAsync(launch.WorkId, launch.Subject, launch.Test, ct, launch.ApprovedNotice);
        var read = await ReadSampleAsync(launch.WorkId, launch.Subject, launch.Test, toPlay: false, ct, launch.ApprovedNotice);
        return read.Work is not { } work || launch.Test || await OpensPreviewsAsync(work, launch.ReleaseId, ct)
            ? read : new(null, AccessDecision.NotFound);
    }

    /// <summary>
    /// Whether anybody may open the previews of this version. Those of a title for sale show nothing of what is sold, which is
    /// checked for the version that runs: it can be from before the price, or one that nobody reviewed.
    /// </summary>
    internal async Task<bool> OpensPreviewsAsync(WorkDetails work, Guid release, CancellationToken ct) =>
        !Paid(work) || market is not null && (await market.Bindings.WithFreePreviewsAsync([release], ct)).Contains(release);

    /// <summary>Who may play it may keep its file, when its maker allows that. Never one for sale, or a remix, which stays here.</summary>
    internal bool MayDownload(WorkReadResult read) => read.Work is { Download: true, RemixCredit: null } work && !Paid(work);

    internal bool Paid(WorkDetails work) => work.Binding?.Sale == true || purchases.Sells(work.Access.Id);

    /// <summary>
    /// The title before its content notice is confirmed: to show that notice, or to report it. Never use it to grant a
    /// launch or media.
    /// </summary>
    public Task<WorkReadResult> ReadNoticeAsync(Guid workId, string? subject, CancellationToken ct) =>
        ReadCoreAsync(workId, subject, preview: false, toPlay: false, ct, null, noticeOnly: true);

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
    public async Task<IReadOnlyList<WorkReadResult>> ReadPlayableAsync(IReadOnlyCollection<Guid> workIds,
        string subject, int wanted, TimeSpan budget, CancellationToken cancellationToken)
    {
        var playable = new List<WorkReadResult>();
        using var timer = new CancellationTokenSource(budget, clock);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            var candidates = new List<WorkDetails>();
            foreach (var id in workIds)
                if (await works.GetAsync(id, timeout.Token) is { } work)
                    candidates.Add(work);
            if (candidates.Count == 0) return playable;
            var rights = await entitlements.GetManyAsync(
                candidates.Select(work => work.Access.WorkspaceId).Distinct().ToList(), timeout.Token);
            foreach (var candidate in candidates)
            {
                WorkReadResult read;
                try
                {
                    read = await ReadCoreAsync(candidate.Access.Id, subject, preview: false, toPlay: true,
                        timeout.Token, approvedNotice: null, rights: rights);
                }
                // Accounts didn't say whether they bought this one. The row goes on without it.
                catch (ProblemException) { continue; }
                if (read.Work is null) continue;
                playable.Add(read);
                if (playable.Count == wanted) break;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        return playable;
    }

    private async Task<WorkReadResult> ReadCoreAsync(Guid workId, string? subject, bool preview, bool toPlay,
        CancellationToken cancellationToken, string? approvedNotice, bool noticeOnly = false,
        IReadOnlyDictionary<string, PublishingEntitlement?>? rights = null, bool sample = false,
        OfferWanted offer = OfferWanted.None)
    {
        if (admission != null && !await admission.AdmittedAsync(subject, cancellationToken))
            return new(null, AccessDecision.NotFound);

        var work = await works.GetAsync(workId, cancellationToken);
        // If commerce configuration conflicts with an accepted grant, neither launch nor checkout is safe.
        if (!preview && work is { RemixCredit: not null } && (work.Binding is not null || purchases.Sells(workId)))
            return new(null, AccessDecision.NotFound);
        if (work is null || founding?.Serves(work.Access.WorkspaceId) == false ||
            !preview && !noticeOnly && work.Content.NoticeVersion() is { } required &&
            required != approvedNotice && confirmations?.Confirmed(workId, required, subject) != true)
            return new(null, AccessDecision.NotFound);

        // The rights a caller just read for several works at once; the work may have moved since, so ask again then.
        var entitlement = rights?.TryGetValue(work.Access.WorkspaceId, out var known) == true
            ? known
            : await entitlements.GetAsync(work.Access.WorkspaceId, cancellationToken);
        WorkspaceMembership? membership = null;
        PersonPlayGrant? grant = null;
        // Anyone may play an open work, so its players never cost a membership lookup.
        if (subject is not null && (preview || !work.Access.Audience.IsOpen()))
        {
            membership = await memberships.GetAsync(work.Access.WorkspaceId, subject, cancellationToken);
            if (!preview && work.Access.Audience == WorkAudience.People)
                grant = await grants.GetAsync(workId, subject, cancellationToken);
        }

        var maker = (await makers.FindAsync([work.Access.WorkspaceId], subject, cancellationToken))
            .GetValueOrDefault(work.Access.WorkspaceId);
        work = work with { Maker = maker?.NextTo(work.Access.Audience) };
        var player = new PlayerContext(subject, membership, grant, maker is not null, operators?.IsOperator(subject) == true);
        var decision = WorkAccess.CanPlay(work.Access, entitlement, player, clock.GetUtcNow(), preview);
        if (decision == AccessDecision.Allowed && toPlay &&
            await PlayReturnsAtAsync(entitlement, subject, cancellationToken) is not null)
            decision = AccessDecision.DownloadLimit;
        // What everyone could once play is said to be offline, instead of never to have been.
        if (decision is AccessDecision.PublisherOffline or AccessDecision.NotFound &&
            work.Access is { Audience: WorkAudience.Public, WasPublic: true, IsHidden: false } &&
            maker is not null && !preview)
            decision = AccessDecision.TitleOffline;
        // An Accounts lookup can open checkout. Only make it after the applicable
        // audience, moderation, publishing and delivery checks have succeeded.
        // Studio preview already requires current editor rights. Every player path, including
        // public launches and subsequent file requests, needs a current buyer grant when mapped.
        // Only the content notice can precede payment. It cannot grant access to the work.
        if (decision == AccessDecision.Allowed && !preview && !noticeOnly && !sample && work.Binding is { } bound)
        {
            // Without an offer this only asks whether a paid title was bought, and nothing about a free one with tips.
            var maySell = (offer == OfferWanted.SaleOrTip || offer == OfferWanted.Sale && bound.Sale) &&
                work.Access.Audience == WorkAudience.Public && !work.Access.IsHidden &&
                maker is not null && await PlayReturnsAtAsync(entitlement, subject: null, cancellationToken) is null;
            var price = market is null ? new TitlePrice(bound.Sale ? TitlePrice.Closed : null, null)
                : await market.PriceAsync(bound, subject,
                    maySell && !await market.Bindings.WaitingAsync(bound.Id, cancellationToken), offer == OfferWanted.SaleOrTip,
                    cancellationToken, entitlement);
            // An operator reviews what is sold here, so they open it without buying it.
            work = work with { Purchase = player.IsOperator ? null : price.Purchase, Tip = price.Tip };
            if (work.Purchase is not null)
                return new(null, AccessDecision.NotFound, entitlement) { Maker = maker, Unbought = work };
        }
        if (decision == AccessDecision.Allowed && !preview && !noticeOnly && !sample && !player.IsOperator &&
            !await purchases.HasAsync(workId, subject, cancellationToken))
            return new(null, AccessDecision.NotFound, entitlement)
            {
                Maker = maker,
                Unbought = work with
                {
                    Purchase = market is null || !await market.OperatorOfferReadyAsync(workId, this, subject, cancellationToken)
                        ? TitlePrice.Closed : await purchases.FindAsync(workId, cancellationToken)
                }
            };
        return new(decision == AccessDecision.Allowed ? work : null, decision, entitlement)
        {
            Maker = maker,
            Offline = decision == AccessDecision.TitleOffline ? work : null
        };
    }
}
