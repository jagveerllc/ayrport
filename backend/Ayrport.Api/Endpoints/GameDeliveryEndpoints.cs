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

public sealed record GameLaunchDto(string EmbedUrl, string ContentOrigin, string BridgeNonce,
    DateTimeOffset ExpiresAt, bool CanSave);
public sealed record RedeemLaunchBody(string? Ticket);

/// <summary>
/// Game delivery's routes: launch tickets for players and editors, and on each launch's own origin the first page
/// (<see cref="LaunchPages"/>), the ticket's redemption and the release's files (<see cref="ReleaseFiles"/>). Every check
/// is in the delivery handlers (Application/Delivery); this keeps what is HTTP: the launch's URL, the host-only session
/// cookie and the per-player limit between finding a ticket and redeeming it.
/// </summary>
public static class GameDeliveryEndpoints
{
    private const string SessionCookie = "__Host-ayrport-game";

    public static void MapGameDeliveryEndpoints(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<GameDeliverySettings>();
        app.MapGet("/api/studio/kits/{kit}", (string kit, HttpContext http) => PracticeHost.Describe(http, settings, kit));
        if (settings.Enabled && settings.SharedLibraries.Count != 0)
            app.MapMethods("/_shared/{sha256}/{filename}", ["GET", "HEAD"], SharedLibraryAsync)
                .RequireHost(settings.SharedHost).OnGameHosts().LimitSharedLibraries();

        app.MapPost("/api/games/{gameId:guid}/launch", (Guid gameId, HttpContext http, IMediator mediator,
            GameDeliverySettings delivery, CancellationToken ct) =>
            LaunchAsync(gameId, http, mediator, delivery, false, ct)).LimitLaunches();
        app.MapPost("/api/stories/{gameId:guid}/launch", (Guid gameId, HttpContext http, JsonElement? body,
            IMediator mediator, GameDeliverySettings delivery, CancellationToken ct) =>
        {
            // The server accepts only paired identifiers. A frame cannot submit a target URL, path or save.
            if (body is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } json &&
                (json.ValueKind != JsonValueKind.Object || json.EnumerateObject().Any()))
                return Task.FromResult(ApiProblems.Invalid("Unexpected reader state."));
            return LaunchAsync(gameId, http, mediator, delivery, true, ct);
        }).AllowKeys(AgentScopes.Read).LimitLaunches()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024));

        app.MapGet("/__launch", (HttpContext http, GameDeliverySettings delivery) =>
            delivery.TryGameHost(http.Request.Host.Host, out _)
                ? LaunchPages.Game(http, delivery, story: http.Request.Query["story"] == "1")
                : ApiProblems.NotFound()).OnGameHosts();

        app.MapPost("/__session", async (RedeemLaunchBody? body, HttpContext http, GameDeliverySettings delivery,
            IMediator mediator, SubjectRateLimits limits, CancellationToken ct) =>
        {
            var found = await mediator.Send(new FindLaunchTicketQuery(
                delivery.TryGameHost(http.Request.Host.Host, out var launchId) ? launchId : null, body?.Ticket), ct);
            if (found.Outcome != DeliveryOutcome.Ok)
                return found.Outcome == DeliveryOutcome.LaunchExpired
                    ? ApiProblems.Problem(404, "launch-expired", "This launch expired. Start the game again.")
                    : ApiProblems.NotFound();
            // The game's origin never sees the player's token, so the launch says whom this redemption counts for:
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
            if (redeemed.Value!.Story) http.Response.Headers["X-Ayrport-Story"] = "1";
            if (redeemed.Value.ContinueSlug is { } slug) http.Response.Headers["X-Ayrport-Continue"] = slug;
            http.Response.Cookies.Append(CookieName(delivery), redeemed.Value.Token,
                SessionCookieOptions(delivery, redeemed.Value.ExpiresAt));
            http.Response.Headers.CacheControl = "no-store";
            return Results.NoContent();
        }).OnGameHosts().LimitGameSessions();

        app.MapMethods("/{**filePath}", ["GET", "HEAD"], (string? filePath, HttpContext http, ReleaseFiles files,
            CancellationToken ct) => files.SendAsync(filePath, http, ct)).OnGameHosts().LimitGameFiles();
    }

    private static async Task<IResult> LaunchAsync(Guid gameId, HttpContext http, IMediator mediator,
        GameDeliverySettings delivery, bool story, CancellationToken ct)
    {
        var query = http.Request.Query;
        var preview = query["preview"] == "true";
        string? workspace = null;
        if (http.User.IsKey())
        {
            if (!story || !preview ||
                AgentGrant.Of(http.User) is not { IsApiKey: true, Editor: true } grant)
                return ApiProblems.Problem(403, "insufficient-scope", "A key can only preview its own workspace.");
            workspace = grant.WorkspaceId;
        }
        if (story && query.Any(q => q.Key is not ("release" or "preview" or "excerpt" or "revision") ||
            q.Value.Count != 1 || q.Key == "preview" && q.Value.ToString() is not ("true" or "false")))
            return ApiProblems.Invalid("Unexpected reader parameters.");
        Guid? Id(string key) => query.TryGetValue(key, out var value)
            ? Guid.TryParse(value, out var id) ? id : Guid.Empty : null;
        var release = Id("release");
        var excerpt = story ? Id("excerpt") : null;
        var revision = story ? Id("revision") : null;
        if (release == Guid.Empty || excerpt == Guid.Empty || revision == Guid.Empty)
            return ApiProblems.NotFound();
        DeliveryHealth.Track(http, preview ? DeliveryAction.Preview : !story ? DeliveryAction.Game :
            excerpt is null ? DeliveryAction.Story : DeliveryAction.Continue);
        var result = await mediator.Send(new LaunchGameCommand(http.User.Subject(), gameId,
            preview, release, story, excerpt, revision, workspace), ct);
        return result.Outcome switch
        {
            DeliveryOutcome.Ok => Launched(http, delivery, result.Value!, story),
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
        GameDeliverySettings delivery, SharedLibraryStore store, CancellationToken ct)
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
    private static IResult Launched(HttpContext http, GameDeliverySettings delivery, IssuedLaunch launch, bool story)
    {
        http.Response.Headers.CacheControl = "no-store";
        var origin = delivery.Origin(launch.LaunchId);
        var bootstrap = story ? "/__launch?story=1" : "/__launch";
        return Results.Ok(new GameLaunchDto(origin + bootstrap + "#ticket=" + Uri.EscapeDataString(launch.Ticket), origin,
            launch.BridgeNonce, launch.ExpiresAt, launch.CanSave));
    }

    internal static string CookieName(GameDeliverySettings delivery) =>
        delivery.Scheme == "https" ? SessionCookie : "ayrport-game";

    /// <summary>
    /// The session cookie: host-only (no Domain), HTTP-only, for the whole origin, until the session ends. Over HTTPS
    /// it is <c>SameSite=None; Partitioned</c>, partitioned by the app's site that embeds the game, including when a
    /// launch is renewed. Whether a launch host is on the app's site depends on each browser's copy of the Public
    /// Suffix List: a game domain under the app's domain becomes a site of its own once it is listed, and browsers
    /// pick up a new entry at different times. That cookie works in both cases; <c>SameSite=Lax</c> stops working in
    /// a cross-site frame. Browsers trust <c>*.localhost</c> as they do HTTPS, so games there get that cookie over HTTP
    /// too: the app may be on <c>localhost</c>, which is another site. Any other local HTTP host stays <c>Lax</c>.
    /// </summary>
    public static CookieOptions SessionCookieOptions(GameDeliverySettings delivery, DateTimeOffset expiresAt)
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
