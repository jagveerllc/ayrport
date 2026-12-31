using Ayrport.Api.Delivery;

namespace Ayrport.Api.Middleware;

public static class WorkHostIsolation
{
    /// <summary>What <see cref="OnWorkHosts"/> says about an endpoint.</summary>
    private sealed class ForWorkHosts;

    /// <summary>A work's own origin has this endpoint. Every other one doesn't exist there, the app's robots.txt included.</summary>
    public static TBuilder OnWorkHosts<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.WithMetadata(new ForWorkHosts());

    /// <summary>
    /// On a work's address only its first page, its session and its files exist: work code is untrusted and must never reach the
    /// app's API. A file of the work under the name of an API route isn't served either. Every answer there, a refusal too, has
    /// the headers of a work's address (<see cref="WorkHeaders"/>).
    /// </summary>
    public static IApplicationBuilder UseWorkHostIsolation(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var delivery = context.RequestServices.GetRequiredService<WorkDeliverySettings>();
            if (!delivery.IsWorkHost(context.Request.Host.Host))
            {
                await next();
                return;
            }
            context.Response.OnStarting(() =>
            {
                WorkHeaders.Protect(context.Response.Headers, delivery);
                return Task.CompletedTask;
            });
            var path = context.Request.Path;
            if (WorkHeaders.IsRefused(context.Request) || path.StartsWithSegments("/api") || path.StartsWithSegments("/mcp") ||
                path.StartsWithSegments("/.well-known/oauth-protected-resource") || path.StartsWithSegments("/health") ||
                context.GetEndpoint()?.Metadata.GetMetadata<ForWorkHosts>() is null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            await next();
        });
}
