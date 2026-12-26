using Ayrport.Api.Auth;
using Ayrport.Application.Access;
using Jagveer.Platform.Contracts.Problems;

namespace Ayrport.Api.Workspaces;

/// <summary>
/// <c>Features:publicAccess=false</c>: catalog, search, media, discussion, profile and game service routes answer only people
/// Accounts admits to this instance; everyone else gets a non-disclosing 404. The content host authenticates its own
/// ticket and session, which are issued by one of these routes.
/// </summary>
public sealed class PrivateInstanceMiddleware(RequestDelegate next)
{
    private static readonly PathString[] Browsing =
        ["/api/works", "/api/collections", "/api/bookmarks", "/api/games", "/api/stories", "/api/explore", "/api/continue",
            "/api/jams", "/api/me/recent-games", "/api/pages", "/api/profiles", "/sitemap.xml", "/mcp"];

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
            if (!await context.RequestServices.GetRequiredService<IPlayerAdmission>()
                    .AdmittedAsync(context.User.Subject(), context.RequestAborted))
                throw new RuleException(StatusCodes.Status404NotFound);
        }
        await next(context);
    }
}
