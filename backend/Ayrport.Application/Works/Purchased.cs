using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using MediatR;

namespace Ayrport.Application.Works;

/// <summary>
/// <c>GET /api/purchases</c>: the cards of the titles that a person bought and can open now, the latest purchase first.
/// They don't have to save one, and a refund takes it off the list.
/// </summary>
public sealed record ListPurchasedQuery(string? Subject) : IRequest<IReadOnlyList<WorkCard>>;

public sealed class ListPurchasedQueryHandler(AccountsTransport accounts, AppInstance app, CreatorSalesOptions settings, IWorkCatalog works)
    : IRequestHandler<ListPurchasedQuery, IReadOnlyList<WorkCard>>
{
    private sealed record Owned(IReadOnlyList<string>? Resources);

    /// <exception cref="AccountsUnavailableException">Accounts didn't answer.</exception>
    public async Task<IReadOnlyList<WorkCard>> Handle(ListPurchasedQuery request, CancellationToken cancellationToken)
    {
        if (request.Subject is not { } owner) return [];
        // Also when nothing is for sale now: what they bought before stays theirs.
        var ids = (await ReadAsync(owner, cancellationToken)).SelectMany(Titles).Distinct().ToArray();
        var cards = await works.ResolveOwnAsync(ids, owner, bought: true, cancellationToken);
        return ids.Where(cards.ContainsKey).Select(id => cards[id]).ToArray();
    }

    private async Task<IReadOnlyList<string>> ReadAsync(string subject, CancellationToken ct)
    {
        using var response = await accounts.SendAsync(HttpMethod.Post, "v1/commerce/purchases", new { product = app.Id, accountSub = subject }, ct);
        // Accounts without a marketplace has no such address.
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        if (!response.IsSuccessStatusCode) throw await AccountsTransport.RefusalAsync(response, ct);
        try
        {
            if ((await response.Content.ReadFromJsonAsync<Owned>(ct))?.Resources is { } resources && resources.All(resource => resource is not null))
                return resources;
        }
        catch (JsonException) { }
        throw new AccountsUnavailableException(new HttpRequestException("Accounts didn't say what the person bought."));
    }

    /// <summary>The titles that a resource opens: the one its creator sells, or those that the operator gave it to.</summary>
    private IEnumerable<Guid> Titles(string resource)
    {
        if (TitleBinding.Title(resource) is { } title) yield return title;
        foreach (var (part, sold) in settings.Resources)
            if (sold == resource && Guid.TryParse(part, out var id)) yield return id;
    }
}
