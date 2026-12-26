using Ayrport.Api.Delivery;

namespace Ayrport.Api.Middleware;

public static class GameHostIsolation
{
    /// <summary>
    /// On a game content host, the API and health endpoints don't exist, and service workers are refused: game
    /// code is untrusted and must never reach the app's API or keep a worker on its origin.
    /// </summary>
    public static IApplicationBuilder UseGameHostIsolation(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var delivery = context.RequestServices.GetRequiredService<GameDeliverySettings>();
            if (delivery.IsGameHost(context.Request.Host.Host) &&
                (context.Request.Path.StartsWithSegments("/api") ||
                 context.Request.Path.StartsWithSegments("/mcp") ||
                 context.Request.Path.StartsWithSegments("/.well-known/oauth-protected-resource") ||
                 context.Request.Path.StartsWithSegments("/health")))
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
