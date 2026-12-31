using Jagveer.Platform.Runtime.SignIn;
using System.Text.Json;
using MediatR;
using Ayrport.Api.Auth;
using Ayrport.Api.Delivery;
using Ayrport.Api.Middleware;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Application.Delivery;
using Ayrport.Application.Workspaces;

namespace Ayrport.Api.Endpoints;

public sealed record WorkLaunchDto(string EmbedUrl, string ContentOrigin, string BridgeNonce,
    DateTimeOffset ExpiresAt, bool CanSave);
public sealed record RedeemLaunchBody(string? Ticket);

/// <summary>
/// Work delivery's routes: launch tickets for players and editors, and on each launch's own origin the first page
/// (<see cref="LaunchPages"/>), the ticket's redemption and the release's files (<see cref="ReleaseFiles"/>). Every check
/// is in the delivery handlers (Application/Delivery); this keeps what is HTTP: the launch's URL, the host-only session
/// cookie and the per-player limit between finding a ticket and redeeming it.
/// </summary>
public static class WorkDeliveryEndpoints
{
    private const string SessionCookie = "__Host-ayrport-work";

    public static void MapWorkDeliveryEndpoints(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<WorkDeliverySettings>();
        if (settings.Enabled && settings.SharedLibraries.Count != 0)
            app.MapMethods("/_shared/{sha256}/{filename}", ["GET", "HEAD"], SharedLibraryAsync)
                .RequireHost(settings.SharedHost).OnWorkHosts().LimitSharedLibraries();

        app.MapPost("/api/works/{workId:guid}/launch", (Guid workId, HttpContext http, IMediator mediator,
            WorkDeliverySettings delivery, CancellationToken ct) =>
            LaunchAsync(workId, http, mediator, delivery, ct)).LimitLaunches();
        app.MapGet("/__launch", (HttpContext http, WorkDeliverySettings delivery) =>
            delivery.TryWorkHost(http.Request.Host.Host, out _)
                ? LaunchPages.Work(http, delivery)
                : ApiProblems.NotFound()).OnWorkHosts();

        app.MapPost("/__session", async (RedeemLaunchBody? body, HttpContext http, WorkDeliverySettings delivery,
            IMediator mediator, SubjectRateLimits limits, CancellationToken ct) =>
        {
            var found = await mediator.Send(new FindLaunchTicketQuery(
                delivery.TryWorkHost(http.Request.Host.Host, out var launchId) ? launchId : null, body?.Ticket), ct);
            if (found.Outcome != DeliveryOutcome.Ok)
                return found.Outcome == DeliveryOutcome.LaunchExpired
                    ? ApiProblems.Problem(404, "launch-expired", "This launch expired. Start the game again.")
                    : ApiProblems.NotFound();
            // The work's origin never sees the player's token, so the launch says whom this redemption counts for:
            // its signed-in player, or an anonymous launch's address. Checked before any control-plane call.
            if (!limits.TryRedeemSession(RateLimits.Partition(found.Value!.Launch.Subject, http)))
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            var redeemed = await mediator.Send(new RedeemLaunchCommand(found.Value), ct);
            switch (redeemed.Outcome)
            {
                case DeliveryOutcome.Ok:
                    break;
                case DeliveryOutcome.ReleaseChanged:
                    return ApiProblems.Problem(409, "release-changed",
                        "A new version of this game is out. Start it again.");
                case DeliveryOutcome.LaunchExpired:
                    return ApiProblems.Problem(404, "launch-expired", "This launch expired. Start the game again.");
                default:
                    return ApiProblems.NotFound();
            }
            if (redeemed.Value!.ContinueSlug is { } slug) http.Response.Headers["X-Ayrport-Continue"] = slug;
            http.Response.Cookies.Append(CookieName(delivery), redeemed.Value.Token,
                SessionCookieOptions(delivery, redeemed.Value.ExpiresAt));
            http.Response.Headers.CacheControl = "no-store";
            return Results.NoContent();
        }).OnWorkHosts().LimitWorkSessions();

        app.MapMethods("/{**filePath}", ["GET", "HEAD"], (string? filePath, HttpContext http, ReleaseFiles files,
            CancellationToken ct) => files.SendAsync(filePath, http, ct)).OnWorkHosts().LimitWorkFiles();
    }

    private static async Task<IResult> LaunchAsync(Guid workId, HttpContext http, IMediator mediator,
        WorkDeliverySettings delivery, CancellationToken ct)
    {
        var query = http.Request.Query;
        var preview = query["preview"] == "true";
        if (http.User.IsKey()) return ApiProblems.NotFound();
        Guid? Id(string key) => query.TryGetValue(key, out var value)
            ? Guid.TryParse(value, out var id) ? id : Guid.Empty : null;
        var release = Id("release");
        var slot = Id("slot");
        var revision = Id("revision");
        if (release == Guid.Empty || slot == Guid.Empty || revision == Guid.Empty)
            return ApiProblems.NotFound();
        DeliveryHealth.Track(http, preview ? DeliveryAction.OwnerPreview : slot is null ? DeliveryAction.Work : DeliveryAction.Continue);
        var result = await mediator.Send(new LaunchWorkCommand(http.User.Subject(), workId,
            preview, release, slot, revision), ct);
        return result.Outcome switch
        {
            DeliveryOutcome.Ok => Launched(http, delivery, result.Value!),
            DeliveryOutcome.Unavailable =>
                ApiProblems.Problem(503, "delivery-unavailable", "Playing is unavailable right now. Try again later."),
            DeliveryOutcome.DownloadLimit => ApiProblems.DownloadLimitReached(),
            DeliveryOutcome.VisitorDownloadLimit => ApiProblems.VisitorDownloadLimitReached(http.User.Subject()),
            DeliveryOutcome.PurchaseRequired => ApiProblems.PurchaseRequired(result.PurchaseUrl),
            _ => ApiProblems.NotFound()
        };
    }

    /// <summary>
    /// One operator-pinned, immutable resource per digest on the shared host. No release ids, launch
    /// credentials or publisher paths here. Anonymous CORS also works for the opaque Origin of a redirect.
    /// </summary>
    private static async Task<IResult> SharedLibraryAsync(string sha256, HttpContext http,
        WorkDeliverySettings delivery, SharedLibraryStore store, CancellationToken ct)
    {
        var headers = http.Response.Headers;
        headers.CacheControl = "no-store";
        if (!delivery.SharedLibraries.TryGetValue(sha256, out var pin) ||
            http.Request.Path.Value != pin.Path || http.Request.QueryString.HasValue)
            return Results.NotFound();

        var (content, encoded) = await store.OpenAsync(sha256, ReleaseFiles.AcceptsBrotli(http.Request), ct);
        if (content is null) return Results.NotFound();

        headers.CacheControl = "public, max-age=31536000, immutable";
        headers.AccessControlAllowOrigin = "*";
        headers["Cross-Origin-Resource-Policy"] = "cross-origin";
        headers["X-Content-Type-Options"] = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; sandbox";
        headers.Vary = "Accept-Encoding";
        if (encoded) headers.ContentEncoding = ReleaseEncodings.Brotli;
        var tag = encoded ? $"{sha256}-{ReleaseEncodings.Brotli}" : sha256;
        return Results.Stream(content, pin.MediaType, entityTag: new($"\"{tag}\""));
    }

    /// <summary>A launch's answer: its embed URL on its own origin, with the ticket only in the fragment.</summary>
    private static IResult Launched(HttpContext http, WorkDeliverySettings delivery, IssuedLaunch launch)
    {
        http.Response.Headers.CacheControl = "no-store";
        var origin = delivery.Origin(launch.LaunchId);
        const string bootstrap = "/__launch";
        return Results.Ok(new WorkLaunchDto(origin + bootstrap + "#ticket=" + Uri.EscapeDataString(launch.Ticket), origin,
            launch.BridgeNonce, launch.ExpiresAt, launch.CanSave));
    }

    internal static string CookieName(WorkDeliverySettings delivery) =>
        delivery.Scheme == "https" ? SessionCookie : "ayrport-work";

    /// <summary>
    /// The session cookie: host-only (no Domain), HTTP-only, for the whole origin, until the session ends. Over HTTPS
    /// it is <c>SameSite=None; Partitioned</c>, partitioned by the app's site that embeds the work, including when a
    /// launch is renewed. Whether a launch host is on the app's site depends on each browser's copy of the Public
    /// Suffix List: a work domain under the app's domain becomes a site of its own once it is listed, and browsers
    /// pick up a new entry at different times. That cookie works in both cases; <c>SameSite=Lax</c> stops working in
    /// a cross-site frame. Browsers trust <c>*.localhost</c> as they do HTTPS, so works there get that cookie over HTTP
    /// too: the app may be on <c>localhost</c>, which is another site. Any other local HTTP host stays <c>Lax</c>.
    /// </summary>
    public static CookieOptions SessionCookieOptions(WorkDeliverySettings delivery, DateTimeOffset expiresAt)
    {
        var secure = delivery.Scheme == "https" || delivery.RootDomain.EndsWith(".localhost", StringComparison.Ordinal);
        var options = new CookieOptions
        {
            HttpOnly = true, Secure = secure, SameSite = secure ? SameSiteMode.None : SameSiteMode.Lax,
            Path = "/", Expires = expiresAt
        };
        if (secure) options.Extensions.Add("Partitioned");
        return options;
    }
}
