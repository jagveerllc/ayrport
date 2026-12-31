using Ayrport.Application.Publishing;
using System.Text.Json;
using Ayrport.Api.Auth;
using Ayrport.Api.Delivery;
using Ayrport.Api.Middleware;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Application.Delivery;
using Ayrport.Application.Previews;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.Measurement;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

/// <summary>A start's answer (docs/contracts.md): what goes into the frame first, and what the player needs before it does.</summary>
/// <param name="ReleaseId">Null for a draft, which is no version yet.</param>
/// <param name="Clean">The page that comes first in the frame, before any start.</param>
/// <param name="Address">The page that lets the frame in. It works once, until <paramref name="ExpiresAt"/>.</param>
public sealed record WorkLaunchDto(Guid LaunchId, Guid? ReleaseId, string Clean, string Address, string Origin, DateTimeOffset ExpiresAt,
    string Entry, string? Chapter, long Bytes, bool CanSave, LaunchedPreview? Preview, JsonElement Contents);

/// <summary><c>POST /api/works/{workId}/launch</c>'s body. Without any of it the whole work begins.</summary>
public sealed record LaunchBody(string? Chapter = null, string? Preview = null, bool Test = false, Guid? Release = null, bool Ahead = false);
public sealed record RedeemLaunchBody(string? Ticket);
/// <summary>The session's token, for Ayrport's worker. The cookie has the same.</summary>
public sealed record WorkSessionDto(string Session);

/// <summary>
/// Work delivery's routes: launches for players and makers, and at each launch's own address Ayrport's pages
/// (<see cref="LaunchPages"/>), the ticket's redemption and the release's files (<see cref="ReleaseFiles"/>). A private test of a
/// draft (<see cref="ArtifactTests"/>) has the same three. Every check is in the delivery handlers (Application/Delivery); this keeps
/// what is HTTP: the launch's address, the session's header and host-only cookie, and the per-player limit between finding a ticket and redeeming it.
/// </summary>
public static class WorkDeliveryEndpoints
{
    private const string SessionCookie = "__Host-ayrport-work";
    /// <summary>What Ayrport's worker sends the session in.</summary>
    internal const string SessionHeader = "Ayrport-Session";

    public static void MapWorkDeliveryEndpoints(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<WorkDeliverySettings>();
        if (settings.Enabled && settings.SharedLibraries.Count != 0)
            app.MapMethods("/_shared/{sha256}/{filename}", ["GET", "HEAD"], SharedLibraryAsync)
                .RequireHost(settings.SharedHost).OnWorkHosts().LimitSharedLibraries();

        const string launches = "/api/works/{workId:guid}/launches/{launchId:guid}";
        app.MapPost("/api/works/{workId:guid}/launch", LaunchAsync).LimitLaunches().WithMetadata(new RequestSizeLimitAttribute(2048));
        app.MapPost(launches + "/shown", async (Guid workId, Guid launchId, HttpContext http, ISender sender, CancellationToken ct) =>
        {
            await sender.Send(new ShowLaunchCommand(http.User.Subject(), workId, launchId), ct);
            return Results.NoContent();
        }).LimitLaunches();
        app.MapPost(launches + "/won", async (Guid workId, Guid launchId, HttpContext http, ISender sender, CancellationToken ct) =>
            await sender.Send(new WinPreviewCommand(http.User.Subject()!, workId, launchId), ct) is { } win
                ? Results.Ok(win) : ApiProblems.NotFound())
            .MeasureOnSuccess("preview_completed").RequireAuthorization().LimitPlayerData();

        MapPage(LaunchPages.Open, (pages, http) => pages.ShowOpen(http));
        MapPage(LaunchPages.Worker, (pages, http) => pages.SendWorker(http));
        MapPage(LaunchPages.Close, (_, http) => LaunchPages.ShowClose(http));
        void MapPage(string path, Func<LaunchPages, HttpContext, IResult> show) =>
            app.MapGet(path, (HttpContext http, WorkDeliverySettings delivery, LaunchPages pages) =>
                delivery.TryWorkHost(http.Request.Host.Host, out _) || ArtifactTests.TryHost(delivery, http.Request.Host.Host, out _)
                    ? show(pages, http) : ApiProblems.NotFound()).OnWorkHosts();
        if (settings.Enabled)
            app.MapGet(LaunchPages.Shared, (string name, HttpContext http, LaunchPages pages) => pages.ShowShared(http, name))
                .RequireHost(settings.StartHost).OnWorkHosts();
        app.MapPost(LaunchPages.Session, RedeemAsync).OnWorkHosts().LimitWorkSessions().WithMetadata(new RequestSizeLimitAttribute(1024));
        app.MapMethods("/{**filePath}", ["GET", "HEAD"], (string? filePath, HttpContext http, WorkDeliverySettings delivery,
            ReleaseFiles files, CancellationToken ct) => ArtifactTests.TryHost(delivery, http.Request.Host.Host, out var test)
                ? ArtifactTests.SendAsync(filePath, test, http, delivery, ct)
                : files.SendAsync(filePath, http, ct)).OnWorkHosts("filePath").LimitWorkFiles();
    }

    private static async Task<IResult> LaunchAsync(Guid workId, LaunchBody? body, HttpContext http, ISender sender,
        WorkDeliverySettings delivery, LaunchPages pages, CancellationToken ct)
    {
        if (http.User.IsKey()) return ApiProblems.NotFound();
        body ??= new();
        DeliveryHealth.Track(http, body.Test ? DeliveryAction.OwnerPreview : body.Ahead ? DeliveryAction.Prefetch :
            body.Preview is not null ? DeliveryAction.Preview : DeliveryAction.Work);
        var result = await sender.Send(new LaunchWorkCommand(http.User.Subject(), workId, body.Chapter, body.Preview, body.Test,
            body.Release, body.Ahead), ct);
        if (result.Value is not { } launch) return Refuse(result, http);
        http.Response.Headers.CacheControl = "no-store";
        var origin = delivery.Origin(launch.LaunchId);
        return Results.Ok(new WorkLaunchDto(launch.LaunchId, launch.ReleaseId, pages.CleanAddress,
            LaunchPages.Address(origin, launch.Ticket), origin, launch.ExpiresAt, launch.Entry, launch.Chapter, launch.Bytes, launch.CanSave, launch.Preview,
            WorkContents.Say(launch.Contents)));
    }

    private static async Task<IResult> RedeemAsync(RedeemLaunchBody? body, HttpContext http, WorkDeliverySettings delivery,
        ISender sender, SubjectRateLimits limits, CancellationToken ct)
    {
        WorkSession session;
        if (ArtifactTests.TryHost(delivery, http.Request.Host.Host, out var test))
        {
            if (await ArtifactTests.RedeemAsync(http, test, body?.Ticket, ct) is not { } tried)
                return ApiProblems.Problem(404, "launch-expired", "This test ended. Start it again in Studio.");
            session = tried;
        }
        else
        {
            var found = await sender.Send(new FindLaunchTicketQuery(
                delivery.TryWorkHost(http.Request.Host.Host, out var launchId) ? launchId : null, body?.Ticket), ct);
            if (found.Value is not { } ticket) return Refuse(found, http);
            // The work's origin never sees the player's token, so the launch says whom this redemption counts for:
            // its signed-in player, or an anonymous launch's address. Checked before anything asks Accounts.
            var player = RateLimits.Partition(ticket.Launch.Subject, http);
            if (!(ticket.Launch.Preview is null ? limits.TryRedeemSession(player) : limits.TryRedeemPreview(player)))
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            var redeemed = await sender.Send(new RedeemLaunchCommand(ticket), ct);
            if (redeemed.Value is not { } opened) return Refuse(redeemed, http);
            session = opened;
        }
        http.Response.Cookies.Append(CookieName(delivery), session.Token, SessionCookieOptions(delivery, session.ExpiresAt));
        return Results.Ok(new WorkSessionDto(session.Token));
    }

    internal static IResult Refuse<T>(DeliveryResult<T> result, HttpContext http) => result.Outcome switch
    {
        DeliveryOutcome.Unavailable =>
            ApiProblems.Problem(503, "delivery-unavailable", "Playing is unavailable right now. Try again later."),
        DeliveryOutcome.DownloadLimit => ApiProblems.DownloadLimitReached(),
        DeliveryOutcome.VisitorDownloadLimit => ApiProblems.VisitorDownloadLimitReached(http.User.Subject()),
        DeliveryOutcome.PurchaseRequired => ApiProblems.PurchaseRequired(result.PurchaseUrl),
        DeliveryOutcome.LaunchExpired => ApiProblems.Problem(404, "launch-expired", "This launch expired. Start it again."),
        DeliveryOutcome.ReleaseChanged => ApiProblems.Problem(409, "release-changed", "A new version is out. Start it again."),
        _ => ApiProblems.NotFound()
    };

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

    /// <summary>The token of a request for a file: Ayrport's worker sends it in a header, and a browser without the worker as a cookie.</summary>
    internal static string? SessionOf(HttpRequest request, WorkDeliverySettings delivery) =>
        request.Headers.TryGetValue(SessionHeader, out var token) ? token.ToString() : request.Cookies[CookieName(delivery)];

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
