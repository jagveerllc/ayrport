using Ayrport.Application.Delivery;
using Ayrport.Application.Publishing;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.Extensions.Logging;

namespace Ayrport.Application.Access;

/// <summary>Local access policy. The offer's availability never decides whether a title is paid.</summary>
public sealed record TitleBinding(Guid Id, Guid? Version, string? Product, bool Sale, bool Tips, string Kind, bool Pending = false)
{
    public static string Resource(Guid id) => $"title-{id:N}";
}

public sealed record ListingWithdrawal(Guid Id, Guid Title, Guid Release);

public interface ITitleBindings
{
    Task<IReadOnlyList<ListingWithdrawal>> ClaimAsync(string product, Guid? id, CancellationToken ct);
    Task ConfirmAsync(Guid receipt, CancellationToken ct);
    Task<bool> WaitingAsync(Guid id, CancellationToken ct);
    Task<IReadOnlyDictionary<Guid, TitleBinding>> FindAsync(Guid[] ids, CancellationToken ct);
    Task<bool> BindAsync(IEditableGame title, string product, bool sale, CancellationToken ct);
    Task<string?> SampleIssueAsync(Guid id, Guid release, string kind, bool live, CancellationToken ct);
}

public sealed record CreatorSales(bool Enabled);

public sealed record CreatorPolicy(int BasisPoints, long MinimumCents, long MaximumCents, long PayoutCents,
    int HoldDays, int RefundDays, int Revision);

public sealed record CreatorListing(string Id, string Product, string Resource, string Kind, string State, string Label,
    long Amount, string Currency, long Revision, string Version, string? Reason, long Fee, CreatorPolicy Policy, string? SampleIssue = null, bool SaleBound = false);

public sealed record TitlePrice(PartForSale? Purchase, PartForSale? Tip)
{
    public static readonly PartForSale Closed = new("", []);
}

/// <summary>The signed service connection and product identity are the same ones used for workspace rights.</summary>
public sealed class CreatorMarket(ITitleBindings bindings, AccountsTransport accounts, AppInstance app, AccountLinks links,
    CreatorSales settings, Purchases legacy, CommerceClient commerce, ILogger<CreatorMarket> logger, IGameDeliveryConfig delivery)
{
    public bool Enabled(Guid id) => settings.Enabled && !legacy.Sells(id);
    public bool CanDeliver(string kind) => kind switch
    {
        PublicationKinds.Poem => true,
        PublicationKinds.Game or PublicationKinds.Story => delivery.Enabled && delivery.CanServeFiles,
        PublicationKinds.Track or PublicationKinds.Image => delivery.CanServeFiles,
        _ => false
    };

    public string Product => app.Id;
    public ITitleBindings Bindings => bindings;

    private sealed record Offer(string Id, string Product, string Resource, string Kind, string Label, long Amount, string Currency, long Revision);
    private sealed record Quote(bool? Granted, Offer[]? Offers);
    private sealed record Withdrawal(bool Withdrawn);

    private static AccountsUnavailableException Invalid() =>
        new(new HttpRequestException("Accounts did not confirm the title, its offer or its purchase."));

    public async Task<TitlePrice> PriceAsync(TitleBinding title, string? subject, bool maySell, CancellationToken ct)
    {
        if (title.Product != app.Id || title.Version is not { } version || legacy.Sells(title.Id))
            throw Invalid();
        var resource = TitleBinding.Resource(title.Id);
        // When sales close, keep verifying existing licenses. A tip never locks a free title.
        var show = settings.Enabled && maySell && !title.Pending && CanDeliver(title.Kind);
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
            ? new(links.Marketplace(resource) + "&offer=" + Uri.EscapeDataString(offer.Id),
                [new CommerceOffer(resource, offer.Label, kind, offer.Amount, offer.Currency)])
            : null;
        return new(title.Sale && !(subject is not null && quote.Granted == true) ? Find("sale") ?? TitlePrice.Closed : null,
            title.Tips ? Find("tip") : null);
    }

    private static bool ValidId(string? id) => id?.StartsWith("listing-", StringComparison.Ordinal) == true &&
        Guid.TryParseExact(id.AsSpan(8), "N", out _);

    public async Task<CreatorListing> SendAsync(IEditableGame title, string subject, string kind, string? action,
        long? amount, long revision, CancellationToken ct)
    {
        var resource = TitleBinding.Resource(title.Id);
        var product = app.Id;
        var workspaceId = title.WorkspaceId;
        var version = title.ActiveReleaseId;
        var answer = action is null
            ? await accounts.SendAsync<CreatorListing>(HttpMethod.Post, "v1/commerce/listings/status",
                new { product, resource, kind, accountSub = subject, workspaceId, version }, ct)
            : await accounts.SendAsync<CreatorListing>(HttpMethod.Post, "v1/commerce/listings",
                new { product, resource, kind, accountSub = subject, workspaceId, label = title.Title,
                    artifactType = title.Kind, version, amount = amount ?? 0, revision, action }, ct);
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
