using Ayrport.Api.Delivery;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Measurement;
using Microsoft.AspNetCore.Cors.Infrastructure;

namespace Ayrport.Api.Middleware;

public static class CrossSiteRequestGuard
{
    /// <summary>
    /// Refuses a state-changing <c>/api</c> request that a browser marks as coming from another site, or from another
    /// origin on this site, unless that origin is the app's (<c>App:PublicUrl</c>, <c>WorkDelivery:AppOrigin</c>).
    /// The app's bearer token never travels with such a request, but a form
    /// post or a POST without a body reaches the server without a CORS question, so this keeps other pages and
    /// works (same-site with the app) from starting anonymous launches from their visitors' browsers. Same-origin
    /// requests and requests without <c>Sec-Fetch-Site</c> (other HTTP clients) pass, and so does a route that says itself
    /// which origins may call it.
    /// </summary>
    public static IApplicationBuilder UseCrossSiteRequestGuard(this IApplicationBuilder app)
    {
        var services = app.ApplicationServices;
        var trusted = new Lazy<HashSet<string>>(() => TrustedOrigins(services));
        return app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (request.Path.StartsWithSegments("/mcp"))
            {
                context.Response.Headers.CacheControl = "no-store";
                if (request.Headers.ContainsKey("Origin") && !trusted.Value.Contains(request.Headers.Origin.ToString()))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
            }
            if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) &&
                !HttpMethods.IsOptions(request.Method) && !HttpMethods.IsTrace(request.Method) &&
                request.Path.StartsWithSegments("/api") && context.GetEndpoint()?.Metadata.GetMetadata<ICorsMetadata>() is null &&
                // The website passes on what a person chose there. The origins of works can't.
                !context.IsWebsiteChoice() &&
                IsRefused(request, trusted.Value))
            {
                throw new ProblemException("cross-site-request", StatusCodes.Status403Forbidden,
                    ProblemCodes.Title(StatusCodes.Status403Forbidden), "Send this from Ayrport itself.");
            }
            await next(context);
        });
    }

    /// <summary>
    /// True when <c>Sec-Fetch-Site</c> is <c>cross-site</c> or <c>same-site</c> and the request's <c>Origin</c> is
    /// missing or not one of <paramref name="trustedOrigins"/>.
    /// </summary>
    public static bool IsRefused(HttpRequest request, IReadOnlySet<string> trustedOrigins)
    {
        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (!string.Equals(site, "cross-site", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(site, "same-site", StringComparison.OrdinalIgnoreCase))
            return false;
        var origin = request.Headers.Origin.ToString();
        return origin.Length == 0 || !trustedOrigins.Contains(origin);
    }

    private static HashSet<string> TrustedOrigins(IServiceProvider services)
    {
        var origins = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { services.GetRequiredService<AppInstance>().PublicUrl };
        if (services.GetRequiredService<WorkDeliverySettings>().AppOrigin is { Length: > 0 } appOrigin) origins.Add(appOrigin);
        return origins;
    }
}
