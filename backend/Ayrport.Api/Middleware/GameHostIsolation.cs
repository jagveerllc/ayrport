using Ayrport.Api.Delivery;
using Microsoft.Extensions.Primitives;

namespace Ayrport.Api.Middleware;

public static class GameHostIsolation
{
    /// <summary>What <see cref="OnGameHosts"/> says about an endpoint.</summary>
    private sealed class ForGameHosts;

    /// <summary>A game's own origin has this endpoint. Every other one doesn't exist there, the app's robots.txt included.</summary>
    public static TBuilder OnGameHosts<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.WithMetadata(new ForGameHosts());

    /// <summary>
    /// On a game content host only its launch, its session and its files exist, and service workers are refused: game
    /// code is untrusted and must never reach the app's API or keep a worker on its origin. A file of the game under the
    /// name of an API route isn't served either. Every answer there, a refusal too, carries the policies of a game's origin.
    /// </summary>
    public static IApplicationBuilder UseGameHostIsolation(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var delivery = context.RequestServices.GetRequiredService<GameDeliverySettings>();
            // At the last moment: a problem clears what was set before it.
            if (delivery.IsGameHost(context.Request.Host.Host))
                context.Response.OnStarting(() =>
                {
                    var headers = context.Response.Headers;
                    headers["Connection-Allowlist"] = delivery.Connections;
                    if (StringValues.IsNullOrEmpty(headers.ContentSecurityPolicy))
                        headers.ContentSecurityPolicy = delivery.RefusalPolicy;
                    return Task.CompletedTask;
                });
            if (delivery.Enabled && string.Equals(context.Request.Host.Host.TrimEnd('.'), delivery.PracticeHost,
                StringComparison.OrdinalIgnoreCase))
            {
                // This origin never reaches auth, route fallbacks, files, launch tickets, or app cookies.
                await PracticeHost.ServeAsync(context, delivery);
                return;
            }
            if (delivery.IsGameHost(context.Request.Host.Host) &&
                (context.Request.Path.StartsWithSegments("/api") ||
                 context.Request.Path.StartsWithSegments("/mcp") ||
                 context.Request.Path.StartsWithSegments("/.well-known/oauth-protected-resource") ||
                 context.Request.Path.StartsWithSegments("/health") ||
                 context.GetEndpoint()?.Metadata.GetMetadata<ForGameHosts>() is null))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            // Browsers mark service-worker script fetches with this header (Service Workers §6.6).
            // Block them on all content paths, including the bootstrap page, while allowing
            // ordinary dedicated/shared workers needed by browser games.
            if (delivery.IsGameHost(context.Request.Host.Host) &&
                (context.Request.Headers.ContainsKey("Service-Worker") ||
                 context.Request.Headers["Sec-Fetch-Dest"] == "serviceworker"))
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next();
        });
}
