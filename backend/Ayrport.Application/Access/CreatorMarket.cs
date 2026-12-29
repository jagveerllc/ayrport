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
    public static string Resource(Guid id) => $"title-{id:N}";
}

public sealed record ListingWithdrawal(Guid Id, Guid Title, Guid Release);

public interface ITitleBindings
{
    Task<IReadOnlyList<ListingWithdrawal>> ClaimAsync(string product, Guid? id, CancellationToken ct);
    Task ConfirmAsync(Guid receipt, CancellationToken ct);
    Task WithdrawDisabledAsync(string product, bool unavailable, CancellationToken ct);
    Task<bool> WaitingAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, TitleBinding>> FindAsync(Guid[] ids, CancellationToken ct);
    Task<bool> BindAsync(IEditableGame title, string product, bool sale, CancellationToken ct);
    Task<string?> SampleIssueAsync(Guid id, Guid release, string kind, bool live, CancellationToken ct);
}

public sealed record CreatorPolicy(int BasisPoints, long MinimumCents, long MaximumCents, long PayoutCents,
    int HoldDays, int RefundDays, int Revision);

public sealed record CreatorListing(string Id, string Product, string Resource, string Kind, string State, string Label,
    long Amount, string Currency, long Revision, string Version, string? Reason, long Fee, CreatorPolicy Policy, string? SampleIssue = null, bool SaleBound = false, string? PublishIssue = null);

public sealed record TitlePrice(PartForSale? Purchase, PartForSale? Tip)
{
    public static readonly PartForSale Closed = new("", []);
}

/// <summary>The signed service connection and product identity are the same ones used for workspace rights.</summary>
public sealed class CreatorMarket(ITitleBindings bindings, AccountsTransport accounts, AppInstance app, AccountLinks links,
    InstanceConfiguration instance, CreatorSalesOptions settings, Purchases legacy, CommerceClient commerce, ILogger<CreatorMarket> logger, IGameDeliveryConfig delivery,
    ILaunchStore launches, IEditionStore editions, IDeliveryMeter meter, IWorkspaceEntitlements entitlements, IMemoryCache cache, TimeProvider clock)
{
    public bool Enabled(Guid id) => settings.CreatorSales && !legacy.Sells(id);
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
    private sealed record Quote(bool? Granted, Offer[]? Offers);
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

    public async Task<TitlePrice> PriceAsync(TitleBinding title, string? subject, bool maySell, CancellationToken ct,
        PublishingEntitlement? grant = null)
    {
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
            throw Invalid();
        var resource = TitleBinding.Resource(title.Id);
        // When sales close, keep verifying existing licenses. A tip never locks a free title.
        if (!show)
        {
            var locked = title.Sale && (subject is null || !await commerce.HasAccessAsync(resource, subject, ct));
            return new(locked ? TitlePrice.Closed : null, null);
        }
        Quote quote;
        try
        {
            quote = await accounts.SendAsync<Quote>(HttpMethod.Post, "v1/commerce/quote",
                new { product = app.Id, resource, accountSub = subject, version }, ct);
            if (quote.Granted is null || quote.Offers is null || quote.Offers.Length > 2 ||
                quote.Offers.DistinctBy(o => o?.Kind).Count() != quote.Offers.Length ||
                quote.Offers.Any(o => o is not { Kind: "sale" or "tip", Label.Length: > 0, Amount: > 0, Revision: > 0, Currency: "usd" }
                    || o.Product != app.Id || o.Resource != resource || !ValidId(o.Id))) throw Invalid();
        }
        catch (ProblemException) when (!title.Sale) { return new(null, null); }

        PartForSale? Find(string kind) => show && quote.Offers.FirstOrDefault(o => o.Kind == kind) is { } offer
            ? new(links.Marketplace(resource) + "&offer=" + Uri.EscapeDataString(offer.Id) + "&artifact=" + Uri.EscapeDataString(title.Kind),
                [new CommerceOffer(resource, offer.Label, kind, offer.Amount, offer.Currency)])
            : null;
        return new(title.Sale && !(subject is not null && quote.Granted == true) ? Find("sale") ?? TitlePrice.Closed : null,
            title.Tips ? Find("tip") : null);
    }

    private static bool ValidId(string? id) => id?.StartsWith("listing-", StringComparison.Ordinal) == true &&
        Guid.TryParseExact(id.AsSpan(8), "N", out _);

    public async Task<CreatorListing> SendAsync(IEditableGame title, string subject, string kind, string? action,
        long? amount, long revision, CancellationToken ct, Guid? replacement = null, int? policyRevision = null)
    {
        var resource = TitleBinding.Resource(title.Id);
        var product = app.Id;
        var workspaceId = title.WorkspaceId;
        var version = replacement ?? title.ActiveReleaseId;
        var answer = action is null
            ? await accounts.SendAsync<CreatorListing>(HttpMethod.Post, "v1/commerce/listings/status",
                new { product, resource, kind, accountSub = subject, workspaceId, version }, ct)
            : await accounts.SendAsync<CreatorListing>(HttpMethod.Post, "v1/commerce/listings",
                new { product, resource, kind, accountSub = subject, workspaceId, label = title.Title,
                    artifactType = title.Kind, version, amount = amount ?? 0, revision, policyRevision, action }, ct);
        if (answer.Product != product || answer.Resource != resource || answer.Kind != kind ||
            (answer.State == "new" ? answer.Revision != 0 : !ValidId(answer.Id) || answer.Revision < 1))
            throw Invalid();
        return answer;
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
