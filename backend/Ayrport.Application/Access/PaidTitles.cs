using Jagveer.Platform.Runtime.Accounts;

namespace Ayrport.Application.Access;

/// <summary>Resolve both individual purchases and shared passes through the same check. Purchases handles validation and reverse lookup.</summary>
public sealed class OperatorPasses(IReadOnlyDictionary<string, string> resources)
{
    private readonly Dictionary<string, string> byTitle = resources.Where(r => !string.IsNullOrEmpty(r.Value))
        .ToDictionary(r => r.Key, r => r.Value, StringComparer.OrdinalIgnoreCase);

    public string? For(Guid id) => byTitle.GetValueOrDefault(id.ToString());
}

/// <summary>
/// Titles that the operator sells on their own (docs/workspaces.md, "Paid titles"). Whoever may see such a title sees its page,
/// its pictures and its price. Opening it takes the purchase.
/// </summary>
public static class PaidTitles
{
    public static string SampleRoot(bool story, string slug) => (story ? "excerpts/" : "gamelets/") + slug + "/";

    /// <summary>Whether it is for sale, whoever asks. It never calls Accounts.</summary>
    public static bool Sells(this Purchases? purchases, Guid title) => purchases?.Sells(title.ToString()) == true;

    /// <summary>Whether this person may open it: it isn't for sale, or they bought it.</summary>
    public static async Task<bool> HasAsync(this Purchases? purchases, Guid title, string? subject, CancellationToken ct) =>
        purchases is null || await purchases.HasAsync(title.ToString(), subject, ct);

    /// <summary>What it costs and where to buy it; null when it isn't for sale.</summary>
    public static async Task<PartForSale?> FindAsync(this Purchases? purchases, Guid title, CancellationToken ct) =>
        purchases is null ? null : await purchases.FindAsync(title.ToString(), ct);

    /// <summary>The titles of a list that this person would have to buy, with what each costs.</summary>
    public static async Task<IReadOnlyDictionary<Guid, PartForSale>> UnboughtAsync(this Purchases? purchases,
        IEnumerable<Guid> titles, string? subject, CancellationToken ct, CreatorMarket? market = null, bool maySell = true,
        GameReadService? access = null)
    {
        var found = new Dictionary<Guid, PartForSale>();
        var ids = titles.Distinct().ToArray();
        if (market is not null && ids.Length > 0)
        {
            var bound = (await market.Bindings.FindAsync(ids, ct)).Values.Where(t => t.Sale).ToArray();
            foreach (var (id, price) in await market.PricesAsync(bound, subject, maySell, ct))
                found[id] = price;
        }
        var sold = ids.Where(title => purchases.Sells(title)).ToArray();
        var bought = await Task.WhenAll(sold.Select(title => purchases.HasAsync(title, subject, ct)));
        Dictionary<string, bool> checkedPasses = [];
        foreach (var (title, has) in sold.Zip(bought))
        {
            if (has) continue;
            // A missing sample closes the offer, never the existing purchase gate.
            if (market != null && !await market.OperatorOfferReadyAsync(title, access, subject, ct, checkedPasses))
                found[title] = TitlePrice.Closed;
            else if (await purchases.FindAsync(title, ct) is { } sale)
                found[title] = sale;
        }
        return found;
    }
}
