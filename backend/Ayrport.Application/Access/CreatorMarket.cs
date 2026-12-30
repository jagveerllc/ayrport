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
public sealed record TitleBinding(Guid Id, Guid? Version, string? Product, bool Sale, bool Tips, string Kind,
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
    Task<string?> SampleIssueAsync(Guid id, Guid release, string kind, bool live, CancellationToken ct);
}

public sealed record CreatorPolicy(int BasisPoints, long MinimumCents, long MaximumCents, long PayoutCents,
    int HoldDays, int RefundDays, int Revision);

/// <param name="State">new, pending, active, paused, rejected or suspended.</param>
/// <param name="Version">The release that the state is about. It can be another than the active one while a new release is reviewed.</param>
/// <param name="SampleIssue">What the creator has to change before it can be sold.</param>
/// <param name="Seller">What the seller still has to do in Accounts: apply, review, attention, payouts, or ready.</param>
/// <param name="Shared">Another owner of the workspace sells it. Whoever asks can pause it and offer it at the same price.</param>
/// <param name="Approved">The release that a review last approved. People may have bought it.</param>
public sealed record CreatorListing(string Id, string Product, string Resource, string Kind, string State, string Label,
    long Amount, string Currency, long Revision, string Version, string? Reason, long Fee, CreatorPolicy Policy, string? SampleIssue = null,
    string? Seller = null, bool Shared = false, string? Approved = null);

/// <summary>Paid sales or tips: how many, how many of them went back, and their cents before tax and for the creator.</summary>
public sealed record SalesTotal(int Count, int Returned, long Net, long Share);

/// <param name="Kind">sale or tip.</param>
public sealed record TitleSalesView(string Kind, string Currency, SalesTotal Period, SalesTotal AllTime);

public sealed record TitlePrice(PartForSale? Purchase, PartForSale? Tip)
{
    public static readonly PartForSale Closed = new("", []);
}

/// <summary>The signed service connection and product identity are the same ones used for workspace rights.</summary>
public sealed class CreatorMarket(ITitleBindings bindings, AccountsTransport accounts, AppInstance app, AccountLinks links,
    InstanceConfiguration instance, CreatorSalesOptions settings, Purchases legacy, CommerceClient commerce, ILogger<CreatorMarket> logger, IGameDeliveryConfig delivery,
    ILaunchStore launches, IEditionStore editions, IDeliveryMeter meter, IWorkspaceEntitlements entitlements, IMemoryCache cache, TimeProvider clock)
{
    public bool OperatorSale(Guid id) => legacy.Sells(id);
    public bool Enabled(Guid id) => settings.CreatorSales && !OperatorSale(id);
    public bool CanDeliver(string kind) => kind switch
    {
        PublicationKinds.Poem => true,
        PublicationKinds.Game or PublicationKinds.Story => delivery.Enabled && delivery.CanServeFiles,
        PublicationKinds.Track or PublicationKinds.Image => delivery.CanServeFiles,
        _ => false
    };

    private bool SalesAvailable => settings.CreatorSales && instance.Enabled("publishing") &&
        instance.Enabled("discovery") && instance.Enabled("delivery");

    // A deployment can disable free excerpts without changing any title records.
    public Task WithdrawDisabledAsync(CancellationToken ct) => bindings.WithdrawDisabledAsync(app.Id, !SalesAvailable, ct);

    public async Task<bool> IsSampleEligibleAsync(TitleBinding title, CancellationToken ct) =>
        !title.Sale || title.Kind != PublicationKinds.Story || title.Version is { } release &&
        await bindings.SampleIssueAsync(title.Id, release, title.Kind, live: true, ct) is null;

    public string Product => app.Id;
    public ITitleBindings Bindings => bindings;

    private sealed record Offer(string Id, string Product, string Resource, string Kind, string Label, long Amount, string Currency, long Revision);
    private sealed record Quote(bool? Granted, Offer[]? Offers, bool Own = false);

    /// <summary>How long a free title waits for the amount of its tip, before it is shown without one.</summary>
    private static readonly TimeSpan TipWait = TimeSpan.FromSeconds(1);
    private sealed record Withdrawal(bool Withdrawn);

    private static AccountsUnavailableException Invalid() =>
        new(new HttpRequestException("Accounts did not confirm the title, its offer or its purchase."));

    // No quota is consumed by checking. Recheck on each real launch and file request.
    public async Task<bool> CanStartAsync(TitleBinding title, string? subject, CancellationToken ct) =>
        title.WorkspaceId is { } workspace &&
        await CanStartAsync(title, subject, await entitlements.GetAsync(workspace, ct), ct);

    private async Task<bool> CanStartAsync(TitleBinding title, string? subject, PublishingEntitlement? grant, CancellationToken ct)
    {
        if (!SalesAvailable || !CanDeliver(title.Kind) || title.Pending || title.Version is not { } release ||
            grant is null || grant.WorkspaceId != title.WorkspaceId || !grant.IsActiveAt(clock.GetUtcNow()) ||
            !await meter.MayStartAsync(grant.WorkspaceId, grant.DeliveryLimitMb, subject, ct)) return false;
        // Use the same validated inventory and local storage check as delivery.
        if (title.Kind is PublicationKinds.Game or PublicationKinds.Story)
            return delivery.HasFile(release, "index.html") &&
                await launches.FindFileAsync(title.Id, release, "index.html", ct) is { Bytes: > 0 };

        var stored = await editions.FindAsync(title.Id, release, preview: false, ct);
        if (NativeEdition.Read(stored?.Json) is not { } edition ||
            title.Sale && edition.SaleIssue(title.Kind) != null) return false;
        if (title.Kind == PublicationKinds.Track)
        {
            if (edition.AudioId is not { } audio || !delivery.HasTrack(audio) ||
                await editions.TrackAsync(title.Id, audio, ct) == null) return false;
            if (edition.ClipAudioId is { } clip && (!delivery.HasTrack(clip) ||
                await editions.ClipAsync(title.Id, audio, clip, ct) == null)) return false;
        }
        if (edition.Images.Length == 0) return title.Kind != PublicationKinds.Image;
        var ids = edition.Images.Select(image => image.Id).Distinct().ToArray();
        var ready = await editions.ImagesAsync(title.Id, ids, ct);
        return ready.Count == ids.Length &&
            ready.Values.All(image => delivery.HasGraphic(image.Id, image.MediaType == "image/svg+xml"));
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
        var prices = await Task.WhenAll(titles.Select(async t => (t.Id, Price: await ListedAsync(t, subject, maySell, ct))));
        return prices.Where(p => p.Price != null).ToDictionary(p => p.Id, p => p.Price!);
    }

    private async Task<PartForSale?> ListedAsync(TitleBinding title, string? subject, bool maySell, CancellationToken ct)
    {
        try
        {
            if ((await FetchPriceAsync(title, subject, show: false, ct)).Purchase is not { } closed) return null;
            if (!maySell || !SalesAvailable || title.Pending || !CanDeliver(title.Kind)) return closed;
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
            return title.Sale ? throw Invalid() : new(null, null);
        var resource = TitleBinding.Resource(title.Id);
        // When sales close, keep verifying existing licenses. A tip never locks a free title.
        if (!show)
        {
            var locked = title.Sale && (subject is null || !await commerce.HasAccessAsync(resource, subject, ct));
            return new(locked ? TitlePrice.Closed : null, null);
        }
        Quote quote;
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!title.Sale) wait.CancelAfter(TipWait);
        try
        {
            quote = await accounts.SendAsync<Quote>(HttpMethod.Post, "v1/commerce/quote",
                new { product = app.Id, resource, accountSub = subject, version }, wait.Token);
            if (quote.Granted is null || quote.Offers is null || quote.Offers.Length > 2 ||
                quote.Offers.DistinctBy(o => o?.Kind).Count() != quote.Offers.Length ||
                quote.Offers.Any(o => o is not { Kind: "sale" or "tip", Label.Length: > 0, Amount: > 0, Revision: > 0, Currency: "usd" }
                    || o.Product != app.Id || o.Resource != resource || !ValidId(o.Id))) throw Invalid();
        }
        catch (Exception ex) when (!title.Sale && (ex is ProblemException || ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new(null, null);
        }

        // Nobody buys their own title. They see what it costs others, and get to their seller settings.
        if (quote.Own)
            return new(title.Sale ? new PartForSale(links.Marketplace(resource) + "&view=sell",
                [.. quote.Offers.Where(o => o.Kind == "sale").Select(o => new CommerceOffer(resource, o.Label, o.Kind, o.Amount, o.Currency))]) : null, null);
        PartForSale? Find(string kind) => show && quote.Offers.FirstOrDefault(o => o.Kind == kind) is { } offer
            ? new(links.Marketplace(resource) + "&offer=" + Uri.EscapeDataString(offer.Id) + "&artifact=" + Uri.EscapeDataString(title.Kind),
                [new CommerceOffer(resource, offer.Label, kind, offer.Amount, offer.Currency)])
            : null;
        return new(title.Sale && !(subject is not null && quote.Granted == true) ? Find("sale") ?? TitlePrice.Closed : null,
            title.Tips ? Find("tip") : null);
    }

    private static bool ValidId(string? id) => id?.StartsWith("listing-", StringComparison.Ordinal) == true &&
        Guid.TryParseExact(id.AsSpan(8), "N", out _);

    /// <param name="action">offer, price or pause, on what <paramref name="status"/> says; null to ask for that.</param>
    public async Task<CreatorListing> SendAsync(IEditableGame title, string subject, string? action, CreatorListing? status,
        CancellationToken ct, Guid? replacement = null)
    {
        var resource = TitleBinding.Resource(title.Id);
        var product = app.Id;
        var kind = title.CreatorSale ? "sale" : "tip";
        var workspaceId = title.WorkspaceId;
        // A draft can ask for the limits of a price before it has a release.
        var version = (replacement ?? title.ActiveReleaseId)?.ToString() ?? "none";
        var rating = PublicationKinds.IsNative(title.Kind) ? null : title.Rating.Suitability;
        var answer = action is null
            ? await accounts.SendAsync<CreatorListing>(HttpMethod.Post, "v1/commerce/listings/status",
                new { product, resource, kind, accountSub = subject, workspaceId, version }, ct)
            : await accounts.SendAsync<CreatorListing>(HttpMethod.Post, "v1/commerce/listings",
                new { product, resource, kind, accountSub = subject, workspaceId, label = title.Title,
                    artifactType = title.Kind, version, rating, amount = title.CreatorPrice, revision = status!.Revision,
                    policyRevision = status.Policy.Revision, action }, ct);
        if (answer.Product != product || answer.Resource != resource || answer.Kind != kind ||
            (answer.State == "new" ? answer.Revision != 0 : !ValidId(answer.Id) || answer.Revision < 1))
            throw Invalid();
        return answer;
    }

    private sealed record Sold(IReadOnlyList<TitleSalesView>? Sales);

    /// <summary>What this person sold of a title, over the last days and altogether. Another owner of its workspace gets nothing.</summary>
    public async Task<IReadOnlyList<TitleSalesView>> SalesAsync(IEditableGame title, string subject, int days, CancellationToken ct)
    {
        var answer = await accounts.SendAsync<Sold>(HttpMethod.Post, "v1/commerce/sales",
            new { product = app.Id, resource = TitleBinding.Resource(title.Id), accountSub = subject, workspaceId = title.WorkspaceId, days }, ct);
        return answer.Sales is { } sales && sales.All(s => s is { Kind: "sale" or "tip", Currency.Length: 3, Period: not null, AllTime: not null })
            ? sales : throw Invalid();
    }

    /// <summary>A takedown must succeed locally even when Accounts cannot acknowledge it yet.</summary>
    public async Task FlushAsync(Guid? title, CancellationToken ct)
    {
        foreach (var item in await bindings.ClaimAsync(app.Id, title, ct))
        {
            try
            {
                var answer = await accounts.SendAsync<Withdrawal>(HttpMethod.Post, "v1/commerce/listings/withdraw",
                    new { product = app.Id, resource = TitleBinding.Resource(item.Title), version = item.Release, receipt = item.Id }, ct);
                if (!answer.Withdrawn) throw Invalid();
                await bindings.ConfirmAsync(item.Id, ct);
            }
            catch (ProblemException ex)
            {
                logger.LogWarning(ex, "Withdrawal {Receipt} is waiting for Accounts", item.Id);
            }
        }
    }
}
