using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// The shared CreatorSales endpoint is absent when only the operator sells titles. In this
/// profile an explicit delivery key enables the narrower operator check, never creator listings.
/// </summary>
internal static class OperatorDelivery
{
    internal static void Map(WebApplication app)
    {
        var options = app.Services.GetRequiredService<CreatorSalesOptions>();
        if (options.CreatorSales || string.IsNullOrEmpty(options.DeliveryCheckKey)) return;
        if (options.DeliveryCheckKey.Length is < 32 or > 256 || options.DeliveryCheckKey.Any(c => c is <= ' ' or > '~'))
            throw new InvalidOperationException("Set Commerce:DeliveryCheckKey to 32–256 printable ASCII characters without spaces.");
        var key = Encoding.UTF8.GetBytes(options.DeliveryCheckKey);
        app.MapPost(DeliveryCheckRequest.Path, (HttpContext http, IDelivery delivery, CancellationToken ct) =>
                CheckAsync(http, delivery, key, ct))
            .AllowAnonymous().WithMetadata(new RequestSizeLimitAttribute(2048)).ExcludeFromDescription();
    }

    private static async Task<IResult> CheckAsync(HttpContext http, IDelivery delivery, byte[] key, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!http.Request.Headers.TryGetValue(DeliveryCheckRequest.KeyHeader, out var sent) || sent.Count != 1 ||
            !CryptographicOperations.FixedTimeEquals(key, Encoding.UTF8.GetBytes(sent.ToString())) ||
            !http.Request.HasJsonContentType()) return Results.NotFound();

        DeliveryCheckRequest? request;
        try { request = await http.Request.ReadFromJsonAsync<DeliveryCheckRequest>(ct); }
        catch (JsonException) { return Results.NotFound(); }
        if (request is not { Kind: "sale", Version: "operator-v1", Resource.Length: > 0 and <= 63,
                Subject.Length: > 0 and <= 255 } || !Guid.TryParseExact(request.Id, "N", out _) ||
            !await delivery.IsReadyAsync(request, ct)) return Results.NotFound();
        http.Response.Headers[DeliveryCheckRequest.ReceiptHeader] = request.Id;
        return Results.NoContent();
    }
}
