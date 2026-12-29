using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Domain.Access;

namespace Ayrport.Api.Endpoints;

/// <summary>Server-to-server check. Never grants access, creates a quote or returns title data.</summary>
internal static class DeliveryCheckEndpoint
{
    internal sealed record Check(string Id, string Product, string Resource, string Version, string Kind, string Subject);

    public static void MapDeliveryCheck(this WebApplication app)
    {
        app.MapPost("/api/commerce/delivery-check", Verify).AllowAnonymous()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2048));
    }

    private static async Task<IResult> Verify(HttpContext http, CreatorSalesOptions sales,
        GameReadService access, CreatorMarket market, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        // The key comes first: without it, no body gets another answer than an address that doesn't exist.
        if (!sales.CreatorSales ||
            !http.Request.Headers.TryGetValue("X-Delivery-Key", out var key) || key.Count != 1 ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sales.DeliveryCheckKey), Encoding.UTF8.GetBytes(key.ToString())) ||
            !http.Request.HasJsonContentType())
            return Results.NotFound();
        Check? body;
        try { body = await http.Request.ReadFromJsonAsync<Check>(ct); }
        catch (JsonException) { return Results.NotFound(); }
        if (body == null || !Guid.TryParseExact(body.Id, "N", out _) || body.Product != market.Product ||
            body.Resource is not { Length: 38 } || !Guid.TryParseExact(body.Resource.AsSpan(6), "N", out var id) ||
            TitleBinding.Resource(id) != body.Resource || !market.Enabled(id) ||
            !Guid.TryParse(body.Version, out var version) || string.IsNullOrWhiteSpace(body.Subject) ||
            body.Subject.Length > 255 || body.Kind is not ("sale" or "tip"))
            return Results.NotFound();

        // The original signed quote already checked the browser's content notice. Recheck the
        // live audience, version, publisher and both levels of quota without issuing a new quote.
        var read = await access.ReadNoticeAsync(id, body.Subject, ct);
        if (read.Game is not { Binding: { } title, Access.Audience: GameAudience.Public } ||
            read.Maker == null || title.Product != market.Product || title.Version != version ||
            !(body.Kind == "sale" ? title.Sale : title.Tips) ||
            await access.PlayReturnsAtAsync(read.Entitlement, null, ct) != null ||
            await market.Bindings.WaitingAsync(id, ct) || !await market.IsSampleEligibleAsync(title, ct) ||
            !await market.CanStartAsync(title, body.Subject, ct))
            return Results.NotFound();
        http.Response.Headers["X-Delivery-Check"] = body.Id;
        return Results.NoContent();
    }
}
