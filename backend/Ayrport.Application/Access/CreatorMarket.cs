using Ayrport.Application.Delivery;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Ayrport.Application.Access;

/// <summary>Local access policy. The offer's availability never decides whether a title is paid.</summary>
public sealed record TitleBinding(Guid Id, Guid? Version, string? Product, bool Sale, bool Tips,
    bool Pending = false, string? WorkspaceId = null)
{
    private const string Prefix = "title-";

    public static string Resource(Guid id) => $"{Prefix}{id:N}";

    /// <summary>The title that a creator sells as this resource; null for a resource of the operator's.</summary>
    public static Guid? Title(string resource) => resource.StartsWith(Prefix, StringComparison.Ordinal) &&
        Guid.TryParseExact(resource.AsSpan(Prefix.Length), "N", out var id) ? id : null;
}

public sealed record ListingWithdrawal(Guid Id, Guid Title, Guid Release);

public interface ITitleBindings
{
    Task<IReadOnlyList<ListingWithdrawal>> ClaimAsync(string product, Guid? id, CancellationToken ct);
    Task ConfirmAsync(Guid receipt, CancellationToken ct);
    Task WithdrawDisabledAsync(string product, bool unavailable, CancellationToken ct);
    Task<bool> WaitingAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, TitleBinding>> FindAsync(Guid[] ids, CancellationToken ct);
    const string ClassificationIssue = "Say in the title’s file what it is: one of the categories game, story, poem, music or picture, and the action that goes with it. A title that is several of them, or none, stays free.";

    /// <summary>What this version is sold as; null when it doesn't say it, or says several.</summary>
    Task<TitleOffering?> OfferingAsync(Guid id, Guid release, CancellationToken ct);
    /// <param name="opening">The title becomes public with the change that this check is for.</param>
    Task<string?> SampleIssueAsync(Guid id, Guid release, bool live, CancellationToken ct, bool opening = false);
    /// <summary>Which of these versions have previews that may be opened before the title is bought.</summary>
    Task<IReadOnlySet<Guid>> WithFreePreviewsAsync(IReadOnlyCollection<Guid> releases, CancellationToken ct);
    /// <summary>Which of these titles for sale have a live version that can be sold, in one question for all of them.</summary>
    Task<IReadOnlySet<Guid>> SellableAsync(IEnumerable<TitleBinding> titles, CancellationToken ct);
}

/// <param name="Type">One of <see cref="CommercialTypes"/>.</param>
/// <param name="Title">What this version calls the title.</param>
/// <param name="IsMature">Whether it is only for adults, which the next version needn't be.</param>
public sealed record TitleOffering(string Type, string Title, bool IsMature);

/// <summary>Where the sale or the tips of a title stand, for its seller.</summary>
public sealed record TitleListing : CommerceListing
{
    public TitleListing(CommerceListing listing) : base(listing) { }

    /// <summary>What the creator has to change before it can be sold.</summary>
    public string? SampleIssue { get; init; }
}

public sealed record TitlePrice(PartForSale? Purchase, PartForSale? Tip)
{
    public static readonly PartForSale Closed = new("", []);
}

/// <summary>The signed service connection and product identity are the same ones used for workspace rights.</summary>
public sealed class CreatorMarket(ITitleBindings bindings, AppInstance app, AccountLinks links,
    InstanceConfiguration instance, CreatorSalesOptions settings, Purchases legacy, CommerceClient commerce, ILogger<CreatorMarket> logger, IWorkDeliveryConfig delivery,
    ILaunchStore launches, IDeliveryMeter meter, IWorkspaceEntitlements entitlements, IMemoryCache cache, TimeProvider clock,
    OperatorPasses passes, IStudioWorkStore works)
{
    public bool OperatorSale(Guid id) => legacy.Sells(id);
    // Share the decision within one catalog read. A pass may appear on several cards.
    internal async Task<bool> OperatorOfferReadyAsync(Guid id, WorkReadService? access, string? subject, CancellationToken ct,
        Dictionary<string, bool>? checkedPasses = null)
    {
        if (access == null || passes.For(id) is not { } resource) return false;
        if (checkedPasses != null && checkedPasses.TryGetValue(resource, out var known)) return known;
        var ready = await OperatorReadyAsync(access, resource, subject, ct);
        if (checkedPasses != null) checkedPasses[resource] = ready;
        return ready;
    }

    // An operator offer may open a whole collection. Resolve the configured resource in this app
    // and recheck each current release, without minting a quote or another checkout grant.
    internal async Task<bool> OperatorReadyAsync(WorkReadService access, string resource, string? subject, CancellationToken ct)
    {
        if (TitleBinding.Title(resource) is not null) return false;
        var found = false;
        foreach (var part in legacy.PartsOf(resource))
        {
            if (!Guid.TryParseExact(part, "D", out var id) || !OperatorSale(id)) return false;
            var read = await access.ReadNoticeAsync(id, subject, ct);
            if (read.Work is not { Binding: null, Access: { HasValidatedRelease: true, Audience: WorkAudience.Public } } work ||
                read.Maker == null || await access.PlayReturnsAtAsync(read.Entitlement, null, ct) != null ||
                await bindings.WaitingAsync(id, ct)) return false;
            var current = await works.FindAsync(id, edit: false, ct);
            if (current is not { ActiveReleaseId: { } release, CreatorProduct: null, CreatorSale: false,
                    CreatorTips: false, IsHidden: false, IsPublished: true, Audience: WorkAudience.Public } ||
                current.WorkspaceId != work.Access.WorkspaceId) return false;
            var title = new TitleBinding(id, release, null, true, false, WorkspaceId: current.WorkspaceId);
            if (!await IsSampleEligibleAsync(title, ct) || !await CanStartAsync(title, subject, ct))
                return false;
            found = true;
        }
        return found;
    }

    public bool Enabled(Guid id) => settings.CreatorSales && !OperatorSale(id);
    public bool CanDeliver => delivery.Enabled && delivery.CanServeFiles;

    private bool DeliveryAvailable => instance.Enabled("publishing") &&
        instance.Enabled("discovery") && instance.Enabled("delivery");
    private bool SalesAvailable => settings.CreatorSales && DeliveryAvailable;

    // A deployment can disable free excerpts without changing any title records.
    public Task WithdrawDisabledAsync(CancellationToken ct) => bindings.WithdrawDisabledAsync(app.Id, !SalesAvailable, ct);

    public async Task<bool> IsSampleEligibleAsync(TitleBinding title, CancellationToken ct) =>
        title.Version is { } release &&
        (title.Sale
            ? await bindings.SampleIssueAsync(title.Id, release, live: true, ct) is null
            : title.Tips && await bindings.OfferingAsync(title.Id, release, ct) is not null);

    public string Product => app.Id;
    public ITitleBindings Bindings => bindings;

    /// <summary>How long a free title waits for the amount of its tip, before it is shown without one.</summary>
    private static readonly TimeSpan TipWait = TimeSpan.FromSeconds(1);

    // No quota is consumed by checking. Recheck on each real launch and file request.
    public async Task<bool> CanStartAsync(TitleBinding title, string? subject, CancellationToken ct) =>
        title.WorkspaceId is { } workspace &&
        await CanStartAsync(title, subject, await entitlements.GetAsync(workspace, ct), ct);

    private async Task<bool> CanStartAsync(TitleBinding title, string? subject, PublishingEntitlement? grant, CancellationToken ct)
    {
        var operatorSale = title is { Product: null, Sale: true, Tips: false } && OperatorSale(title.Id);
        if (!DeliveryAvailable || (!settings.CreatorSales && !operatorSale) ||
            !CanDeliver || title.Pending || title.Version is not { } release ||
            grant is null || grant.WorkspaceId != title.WorkspaceId || !grant.IsActiveAt(clock.GetUtcNow()) ||
            !await meter.MayStartAsync(grant.WorkspaceId, grant.DeliveryLimitMb, subject, ct)) return false;
        // The same check as delivery's: the page that it begins with is there.
        return await launches.FindEntryAsync(title.Id, release, ct) is { } entry && delivery.HasFile(release, entry);
    }

    /// <param name="tips">Whether the answer needs the title's tip too, or only what it costs.</param>
    public async Task<TitlePrice> PriceAsync(TitleBinding title, string? subject, bool maySell, bool tips, CancellationToken ct,
        PublishingEntitlement? grant = null)
    {
        // Preparing an offer takes much longer than asking whether they bought it, so who did opens it without one.
        if (maySell && title.Sale && !(tips && title.Tips) && (await FetchPriceAsync(title, subject, show: false, ct)).Purchase is null)
            return new(null, null);
        var show = maySell && (grant is null ? await CanStartAsync(title, subject, ct)
            : await CanStartAsync(title, subject, grant, ct)) && await IsSampleEligibleAsync(title, ct);
        return await FetchPriceAsync(title, subject, show, ct);
    }

    /// <summary>
    /// What a list says about the titles this person hasn't bought. It has no link: only a title's own page offers it to
    /// the person who asks. So everyone gets the same price, at most a minute old, and a list doesn't fail with Accounts.
    /// </summary>
    internal async Task<IReadOnlyDictionary<Guid, PartForSale>> PricesAsync(TitleBinding[] titles, string? subject,
        bool maySell, CancellationToken ct)
    {
        // Recheck publication of the exact samples before consulting the price cache.
        var available = maySell && SalesAvailable ? await bindings.SellableAsync(titles.Where(t => !t.Pending), ct) : new HashSet<Guid>();
        var prices = await Task.WhenAll(titles.Select(async t =>
            (t.Id, Price: await ListedAsync(t, subject, available.Contains(t.Id), ct))));
        return prices.Where(p => p.Price != null).ToDictionary(p => p.Id, p => p.Price!);
    }

    private async Task<PartForSale?> ListedAsync(TitleBinding title, string? subject, bool maySell, CancellationToken ct)
    {
        try
        {
            if ((await FetchPriceAsync(title, subject, show: false, ct)).Purchase is not { } closed) return null;
            if (!maySell || !SalesAvailable || title.Pending || !CanDeliver) return closed;
            return await cache.GetOrCreateAsync((typeof(CreatorMarket), title.Id, title.Version), async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
                return (await FetchPriceAsync(title, subject: null, show: true, ct)).Purchase is { } price
                    ? price with { Url = "" } : closed;
            });
        }
        catch (ProblemException) { return TitlePrice.Closed; }
    }

    private async Task<TitlePrice> FetchPriceAsync(TitleBinding title, string? subject, bool show, CancellationToken ct)
    {
        if (title.Product != app.Id || title.Version is not { } version || legacy.Sells(title.Id))
            // Only its tips are missing then. A title for sale stays closed until the operator sorts it out.
            return title.Sale ? throw new AccountsUnavailableException(new HttpRequestException("The title is for sale somewhere else.")) : new(null, null);
        var resource = TitleBinding.Resource(title.Id);
        // When sales close, keep verifying existing licenses. A tip never locks a free title.
        if (!show)
        {
            var locked = title.Sale && (subject is null || !await commerce.HasAccessAsync(resource, subject, ct));
            return new(locked ? TitlePrice.Closed : null, null);
        }
        CommerceQuote quote;
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!title.Sale) wait.CancelAfter(TipWait);
        try { quote = await commerce.QuoteAsync(resource, version.ToString(), subject, wait.Token); }
        catch (Exception ex) when (!title.Sale && (ex is ProblemException || ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new(null, null);
        }

        PartForSale? Find(string kind, string? url = null) => quote.Offers.FirstOrDefault(o => o.Kind == kind) is { } offer
            ? new(url ?? links.Buy(offer), [new CommerceOffer(resource, offer.Label, kind, offer.Amount, offer.Currency)]) : null;
        // Nobody buys their own title. They see what it costs others, and get to their seller settings.
        if (quote.Own)
            return new(title.Sale ? Find("sale", links.Selling(resource)) ?? new PartForSale(links.Selling(resource), []) : null, null);
        return new(title.Sale && !(subject is not null && quote.Granted) ? Find("sale") ?? TitlePrice.Closed : null,
            title.Tips ? Find("tip") : null);
    }

    /// <param name="action">offer, price or pause, on what <paramref name="status"/> says; null to ask for that.</param>
    public async Task<CommerceListing> SendAsync(IEditableWork title, string subject, string? action, CommerceListing? status,
        CancellationToken ct, Guid? replacement = null)
    {
        // A draft can ask for the limits of a price before it has a release.
        var listing = new CommerceListingRequest(TitleBinding.Resource(title.Id), title.CreatorSale ? "sale" : "tip", subject,
            title.WorkspaceId, (replacement ?? title.ActiveReleaseId)?.ToString() ?? "none");
        if (action is null) return await commerce.ReadListingAsync(listing, ct);

        // A price change follows the existing listing, even while another version is in review.
        // Accounts pauses by its original binding, including after retention removed the files.
        TitleOffering? proposed = null;
        if (action != "pause")
        {
            var version = action == "price" ? status!.Version : listing.Version;
            if (!Guid.TryParse(version, out var release) ||
                (proposed = await bindings.OfferingAsync(title.Id, release, ct)) is null)
                throw new RuleException(409, ITitleBindings.ClassificationIssue);
        }
        return await commerce.ChangeListingAsync(listing with
        {
            Action = action, Label = proposed?.Title ?? title.Title, ArtifactType = proposed?.Type, Amount = title.CreatorPrice, Revision = status!.Revision,
            Rating = (proposed?.IsMature ?? title.Content.IsMature) ? "mature" : "general", PolicyRevision = status.Policy.Revision
        }, ct);
    }

    /// <summary>What this person sold of a title, over the last days and altogether. Another owner of its workspace gets nothing.</summary>
    public Task<IReadOnlyList<CommerceSales>> SalesAsync(IEditableWork title, string subject, int days, CancellationToken ct) =>
        commerce.ReadSalesAsync(TitleBinding.Resource(title.Id), subject, title.WorkspaceId, days, ct);

    /// <summary>A takedown must succeed locally even when Accounts cannot acknowledge it yet.</summary>
    public async Task FlushAsync(Guid? title, CancellationToken ct)
    {
        foreach (var item in await bindings.ClaimAsync(app.Id, title, ct))
        {
            try
            {
                await commerce.WithdrawAsync(TitleBinding.Resource(item.Title), item.Release.ToString(), item.Id, ct);
                await bindings.ConfirmAsync(item.Id, ct);
            }
            catch (ProblemException ex)
            {
                logger.LogWarning(ex, "Withdrawal {Receipt} is waiting for Accounts", item.Id);
            }
        }
    }
}
