using Jagveer.Platform.Runtime.Measurement;
using Ayrport.Api.Auth;
using Ayrport.Api.Delivery;
using Ayrport.Api.Middleware;
using Ayrport.Api.Startup;
using Ayrport.Application.Delivery;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

public static class GameletLaunchEndpoints
{
    private const string Base = "/api/games/{gameId:guid}/gamelets";
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    internal sealed record LaunchBody(Guid RevisionId, bool Preview = false);
    internal sealed record CompletionBody(string? Outcome);

    public static void MapGameletLaunchEndpoints(this WebApplication app)
    {
        app.MapPost(Base + "/{gameletId:guid}/launch", LaunchAsync)
            .AllowKeys(AgentScopes.Read).LimitGameletLaunches().WithMetadata(new RequestSizeLimitAttribute(2048));
        app.MapPost("/api/stories/{gameId:guid}/excerpts/{gameletId:guid}/launch",
            (Guid gameId, Guid gameletId, LaunchBody body, HttpContext http, GameDeliverySettings delivery,
                ISender sender, CancellationToken ct) =>
                IssueAsync(gameId, gameletId, body, http, delivery, sender, true, ct))
            .AllowKeys(AgentScopes.Read).LimitGameletLaunches().WithMetadata(new RequestSizeLimitAttribute(2048));
        app.MapGet(Base + "/progress", ProgressAsync).RequireAuthorization().LimitPlayerData();
        app.MapPost(Base + "/{gameletId:guid}/launches/{launchId:guid}/complete", CompleteAsync).MeasureOnSuccess("gamelet_completed")
            .RequireAuthorization().LimitPlayerData().WithMetadata(new RequestSizeLimitAttribute(1024));

        app.MapPost("/api/games/{gameId:guid}/launches/{launchId:guid}/gamelets/{slug}/complete", CompleteInGameAsync).MeasureOnSuccess("gamelet_completed")
            .RequireAuthorization().LimitPlayerData().WithMetadata(new RequestSizeLimitAttribute(1024));
        app.MapGet("/__gamelet", Bootstrap).OnGameHosts();
        app.MapPost("/__gamelet/session", RedeemAsync).OnGameHosts().LimitGameSessions()
            .WithMetadata(new RequestSizeLimitAttribute(1024));
    }

    private static Task<IResult> LaunchAsync(Guid gameId, Guid gameletId, LaunchBody body, HttpContext http,
        GameDeliverySettings delivery, ISender sender, CancellationToken ct) =>
        IssueAsync(gameId, gameletId, body, http, delivery, sender, false, ct);

    private static async Task<IResult> IssueAsync(Guid gameId, Guid gameletId, LaunchBody body, HttpContext http,
        GameDeliverySettings delivery, ISender sender, bool excerpt, CancellationToken ct)
    {
        string? workspace = null;
        if (http.User.IsKey())
        {
            // A script may inspect a private preview, but never impersonate a player.
            if (!body.Preview || AgentGrant.Of(http.User) is not { IsApiKey: true, Editor: true } grant)
                return ApiProblems.Problem(403, "insufficient-scope",
                    "A gamelet key can only preview its own workspace.");
            workspace = grant.WorkspaceId;
        }
        DeliveryHealth.Track(http, body.Preview ? DeliveryAction.Preview : excerpt ? DeliveryAction.Excerpt :
            http.Request.Headers["X-Ayrport-Prefetch"] == "1" ? DeliveryAction.Prefetch : DeliveryAction.Gamelet);
        var result = await sender.Send(new LaunchGamelet(http.User.Subject(), workspace, gameId, gameletId,
            body.RevisionId, body.Preview, excerpt), ct);
        if (result.Value is not { } launch) return Refuse(result.Outcome, http);
        var origin = delivery.Origin(launch.LaunchId);
        return Results.Ok(new
        {
            launch.LaunchId, EmbedUrl = origin + "/__gamelet#ticket=" + Uri.EscapeDataString(launch.Ticket),
            ContentOrigin = origin, launch.BridgeNonce, launch.ExpiresAt, launch.CanSave,
            Entry = excerpt ? "excerpt" : "project",
            launch.Entry.Slug, launch.Entry.ReleaseId, launch.Entry.PackageBytes, launch.Entry.Mode
        });
    }

    private static async Task<IResult> ProgressAsync(Guid gameId, HttpContext http, ISender sender, CancellationToken ct)
    {
        if (http.User.Subject() is not { } subject) return Results.Unauthorized();
        var progress = await sender.Send(new ReadGameletProgress(gameId, subject), ct);
        return progress == null ? ApiProblems.NotFound() : Results.Ok(progress);
    }

    private static async Task<IResult> CompleteAsync(Guid gameId, Guid gameletId, Guid launchId, CompletionBody body,
        HttpContext http, ISender sender, CancellationToken ct)
    {
        if (http.User.Subject() is not { } subject) return Results.Unauthorized();
        if (body.Outcome != "won")
            return ApiProblems.Invalid("Report a completed challenge with outcome won.");
        var win = await sender.Send(new WinGamelet(gameId, gameletId, launchId, subject), ct);
        return win == null ? ApiProblems.NotFound() : Results.Ok(win);
    }

    private static async Task<IResult> CompleteInGameAsync(Guid gameId, string slug, Guid launchId,
        CompletionBody body, HttpContext http, ISender sender, CancellationToken ct)
    {
        if (http.User.Subject() is not { } subject) return Results.Unauthorized();
        if (slug.Length is < 1 or > 64) return ApiProblems.NotFound();
        if (body.Outcome != "won")
            return ApiProblems.Invalid("Report a completed challenge with outcome won.");
        var win = await sender.Send(new WinInGame(gameId, slug, launchId, subject), ct);
        return win == null ? ApiProblems.NotFound() : Results.Ok(win);
    }

    private static IResult Bootstrap(HttpContext http, GameDeliverySettings delivery) =>
        delivery.TryGameHost(http.Request.Host.Host, out _)
            ? LaunchPages.Gamelet(http, delivery)
            : ApiProblems.NotFound();

    private static async Task<IResult> RedeemAsync(RedeemLaunchBody body, HttpContext http,
        GameDeliverySettings delivery, ISender sender, SubjectRateLimits limits, CancellationToken ct)
    {
        if (!delivery.TryGameHost(http.Request.Host.Host, out var id)) return ApiProblems.NotFound();
        var found = await sender.Send(new FindGameletTicket(id, body.Ticket), ct);
        if (found.Value is not { } attempt) return Refuse(found.Outcome, http);
        if (!limits.TryRedeemGamelet(RateLimits.Partition(attempt.Subject, http)))
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        var redeemed = await sender.Send(new RedeemGamelet(attempt), ct);
        if (redeemed.Value is not { } session) return Refuse(redeemed.Outcome, http);
        http.Response.Headers.CacheControl = "no-store";
        if (session.Entry.Mode is { } mode)
            http.Response.Headers["X-Ayrport-Preview"] = mode;
        else if (session.Entry.Excerpt)
            http.Response.Headers["X-Ayrport-Excerpt"] = session.Entry.Slug;
        else
        {
            http.Response.Headers["X-Ayrport-Gamelet"] = session.Entry.Slug;
            if (session.Entry.PackageBytes is { } bytes)
                http.Response.Headers["X-Ayrport-Package-Bytes"] = bytes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        http.Response.Cookies.Append(Cookie(delivery), session.Token,
            GameDeliveryEndpoints.SessionCookieOptions(delivery, session.ExpiresAt));
        return Results.NoContent();
    }

    internal static string Cookie(GameDeliverySettings delivery) =>
        delivery.Scheme == "https" ? "__Host-ayrport-gamelet" : "ayrport-gamelet";

    private static IResult Refuse(DeliveryOutcome outcome, HttpContext http) => outcome switch
    {
        DeliveryOutcome.Unavailable => ApiProblems.Problem(503, "delivery-unavailable",
            "Playing is unavailable right now. Try again later."),
        DeliveryOutcome.DownloadLimit => ApiProblems.DownloadLimitReached(),
        DeliveryOutcome.VisitorDownloadLimit => ApiProblems.VisitorDownloadLimitReached(http.User.Subject()),
        _ => ApiProblems.NotFound()
    };
}
