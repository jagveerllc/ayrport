using Ayrport.Application.Access;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Runtime.Accounts;
using MediatR;

namespace Ayrport.Application.Works;

/// <summary>
/// <c>GET /api/purchases</c>: the cards of the titles that a person bought and can open now, the latest purchase first.
/// They don't have to save one, and a refund takes it off the list.
/// </summary>
public sealed record ListPurchasedQuery(string? Subject) : IRequest<IReadOnlyList<WorkCard>>;

public sealed class ListPurchasedQueryHandler(CommerceClient commerce, Purchases purchases, IWorkCatalog works)
    : IRequestHandler<ListPurchasedQuery, IReadOnlyList<WorkCard>>
{
    /// <exception cref="Jagveer.Platform.Contracts.Problems.AccountsUnavailableException">Accounts didn't answer.</exception>
    public async Task<IReadOnlyList<WorkCard>> Handle(ListPurchasedQuery request, CancellationToken cancellationToken)
    {
        if (request.Subject is not { } owner) return [];
        // Also when nothing is for sale now: what they bought before stays theirs.
        var ids = (await commerce.ReadPurchasesAsync(owner, cancellationToken)).SelectMany(Titles).Distinct().ToArray();
        var cards = await works.ResolveOwnAsync(ids, owner, bought: true, cancellationToken);
        return ids.Where(cards.ContainsKey).Select(id => cards[id]).ToArray();
    }

    /// <summary>The titles that a resource opens: the one its creator sells, or those that the operator gave it to.</summary>
    private IEnumerable<Guid> Titles(string resource)
    {
        if (TitleBinding.Title(resource) is { } title) yield return title;
        foreach (var part in purchases.PartsOf(resource))
            if (Guid.TryParse(part, out var id)) yield return id;
    }
}
