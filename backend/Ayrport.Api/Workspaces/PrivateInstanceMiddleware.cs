using Ayrport.Api.Auth;
using Ayrport.Application.Access;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Api.Workspaces;

/// <summary>
/// <c>Features:publicAccess=false</c>: catalog, search, media, discussion, profile and work service routes answer only people
/// Accounts admits to this instance; everyone else gets a non-disclosing 404. The content host authenticates its own
/// ticket and session, which are issued by one of these routes, and so does a route with <see cref="TicketAdmits"/>.
/// </summary>
public sealed class PrivateInstanceMiddleware(RequestDelegate next)
{
    /// <summary>
    /// On an endpoint that can't know who asks before it has read a ticket: a browser sends no token with a WebSocket.
    /// It must ask <see cref="IPlayerAdmission"/> about the ticket's player itself.
    /// </summary>
    public sealed class TicketAdmits;

    private static readonly PathString[] Browsing =
        ["/api/remixes", "/api/makers", "/api/works", "/api/collections", "/api/bookmarks", "/api/purchases", "/api/downloads", "/api/explore", "/api/continue",
            "/api/jams", "/api/me/recent-works", "/api/pages", "/api/profiles", "/api/reports", "/sitemap.xml", "/mcp"];

    public async Task InvokeAsync(HttpContext context)
    {
        if (Browsing.Any(path => context.Request.Path.StartsWithSegments(path)))
        {
            // Pictures that everyone may see on a public instance would otherwise stay in shared caches.
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.CacheControl = "private, no-store";
                return Task.CompletedTask;
            });
            if (context.GetEndpoint()?.Metadata.GetMetadata<TicketAdmits>() is null &&
                !await context.RequestServices.GetRequiredService<IPlayerAdmission>()
                    .AdmittedAsync(context.User.Subject(), context.RequestAborted))
                throw new RuleException(StatusCodes.Status404NotFound);
        }
        await next(context);
    }
}
