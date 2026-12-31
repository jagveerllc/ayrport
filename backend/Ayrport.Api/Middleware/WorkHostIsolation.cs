using Ayrport.Api.Delivery;
using Microsoft.Extensions.Primitives;

namespace Ayrport.Api.Middleware;

public static class WorkHostIsolation
{
    /// <summary>What <see cref="OnWorkHosts"/> says about an endpoint.</summary>
    private sealed class ForWorkHosts;

    /// <summary>A work's own origin has this endpoint. Every other one doesn't exist there, the app's robots.txt included.</summary>
    public static TBuilder OnWorkHosts<TBuilder>(this TBuilder endpoint) where TBuilder : IEndpointConventionBuilder =>
        endpoint.WithMetadata(new ForWorkHosts());

    /// <summary>
    /// On a work content host only its launch, its session and its files exist, and service workers are refused: work
    /// code is untrusted and must never reach the app's API or keep a worker on its origin. A file of the work under the
    /// name of an API route isn't served either. Every answer there, a refusal too, carries the policies of a work's origin.
    /// </summary>
    public static IApplicationBuilder UseWorkHostIsolation(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var delivery = context.RequestServices.GetRequiredService<WorkDeliverySettings>();
            // At the last moment: a problem clears what was set before it.
            if (delivery.IsWorkHost(context.Request.Host.Host))
                context.Response.OnStarting(() =>
                {
                    var headers = context.Response.Headers;
                    headers["Connection-Allowlist"] = delivery.Connections;
                    if (StringValues.IsNullOrEmpty(headers.ContentSecurityPolicy))
                        headers.ContentSecurityPolicy = delivery.RefusalPolicy;
                    return Task.CompletedTask;
                });
            if (ArtifactTests.TryHost(delivery, context.Request.Host.Host, out var testId))
            {
                await ArtifactTests.ServeAsync(context, delivery, testId);
                return;
            }
            if (delivery.IsWorkHost(context.Request.Host.Host) &&
                (context.Request.Path.StartsWithSegments("/api") ||
                 context.Request.Path.StartsWithSegments("/mcp") ||
                 context.Request.Path.StartsWithSegments("/.well-known/oauth-protected-resource") ||
                 context.Request.Path.StartsWithSegments("/health") ||
                 context.GetEndpoint()?.Metadata.GetMetadata<ForWorkHosts>() is null))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            // Browsers mark service-worker script fetches with this header (Service Workers §6.6).
            // Block them on all content paths, including the bootstrap page, while allowing
            // ordinary dedicated/shared workers needed by browser works.
            if (delivery.IsWorkHost(context.Request.Host.Host) &&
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
