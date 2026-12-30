using Ayrport.Domain.Access;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Accounts;

namespace Ayrport.Application.Access;

/// <summary>
/// Accounts asks before it takes a payment. The browser confirmed what the title warns of when it got its price, so this looks at
/// everything else: the audience, the version, the publisher and both levels of quota.
/// </summary>
public sealed class TitleDelivery(GameReadService access, CreatorMarket market) : IDelivery
{
    public async Task<bool> IsReadyAsync(DeliveryCheckRequest request, CancellationToken ct)
    {
        if (request.Product != market.Product || string.IsNullOrWhiteSpace(request.Subject)) return false;
        if (request.Version == "operator-v1")
            return request.Kind == "sale" && await market.OperatorReadyAsync(access, request.Resource, request.Subject, ct);
        if (request.Kind is not ("sale" or "tip") || TitleBinding.Title(request.Resource) is not { } id ||
            TitleBinding.Resource(id) != request.Resource || !market.Enabled(id) ||
            !Guid.TryParse(request.Version, out var version)) return false;
        var read = await access.ReadNoticeAsync(id, request.Subject, ct);
        return read.Game is { Binding: { } title, Access.Audience: GameAudience.Public } && read.Maker != null &&
            title.Product == market.Product && title.Version == version && title.Id == id &&
            title.Kind == read.Game.Kind && title.WorkspaceId == read.Game.Access.WorkspaceId &&
            (request.Kind == "sale" ? title.Sale : title.Tips) &&
            await access.PlayReturnsAtAsync(read.Entitlement, null, ct) == null && !await market.Bindings.WaitingAsync(id, ct) &&
            await market.IsSampleEligibleAsync(title, ct) && await market.CanStartAsync(title, request.Subject, ct);
    }
}
