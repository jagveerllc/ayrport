using System.Globalization;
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

public static class PreviewLaunchEndpoints
{
    private const string Base = "/api/works/{workId:guid}/previews";
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    internal sealed record LaunchBody(Guid RevisionId, bool Preview = false);
    internal sealed record CompletionBody(string? Outcome);

    public static void MapPreviewLaunchEndpoints(this WebApplication app)
    {
        app.MapPost(Base + "/{previewId:guid}/launch", LaunchAsync)
            .AllowKeys(AgentScopes.Read).LimitPreviewLaunches().WithMetadata(new RequestSizeLimitAttribute(2048));
        app.MapGet(Base + "/progress", ProgressAsync).RequireAuthorization().LimitPlayerData();
        app.MapPost(Base + "/{previewId:guid}/launches/{launchId:guid}/complete", CompleteAsync).MeasureOnSuccess("preview_completed")
            .RequireAuthorization().LimitPlayerData().WithMetadata(new RequestSizeLimitAttribute(1024));

        app.MapPost("/api/works/{workId:guid}/launches/{launchId:guid}/previews/{slug}/complete", CompleteInWorkAsync).MeasureOnSuccess("preview_completed")
            .RequireAuthorization().LimitPlayerData().WithMetadata(new RequestSizeLimitAttribute(1024));
        app.MapGet("/__preview", Bootstrap).OnWorkHosts();
        app.MapPost("/__preview/session", RedeemAsync).OnWorkHosts().LimitWorkSessions()
            .WithMetadata(new RequestSizeLimitAttribute(1024));
    }

    private static async Task<IResult> LaunchAsync(Guid workId, Guid previewId, LaunchBody body, HttpContext http,
        WorkDeliverySettings delivery, ISender sender, CancellationToken ct)
    {
        string? workspace = null;
        if (http.User.IsKey())
        {
            // A script may inspect a private preview, but never impersonate a player.
            if (!body.Preview || AgentGrant.Of(http.User) is not { IsApiKey: true, Editor: true } grant)
                return ApiProblems.Problem(403, "insufficient-scope",
                    "An API key can only preview its own workspace.");
            workspace = grant.WorkspaceId;
        }
        DeliveryHealth.Track(http, body.Preview ? DeliveryAction.OwnerPreview :
            http.Request.Headers["X-Ayrport-Prefetch"] == "1" ? DeliveryAction.Prefetch : DeliveryAction.Preview);
        var result = await sender.Send(new LaunchPreview(http.User.Subject(), workspace, workId, previewId,
            body.RevisionId, body.Preview), ct);
        if (result.Value is not { } launch) return Refuse(result.Outcome, http);
        var origin = delivery.Origin(launch.LaunchId);
        return Results.Ok(new
        {
            launch.LaunchId, EmbedUrl = origin + "/__preview#ticket=" + Uri.EscapeDataString(launch.Ticket),
            ContentOrigin = origin, launch.BridgeNonce, launch.ExpiresAt, launch.CanSave,
            Entry = "project",
            launch.Entry.Slug, launch.Entry.ReleaseId, launch.Entry.PackageBytes, launch.Entry.Mode
        });
    }

    private static async Task<IResult> ProgressAsync(Guid workId, HttpContext http, ISender sender, CancellationToken ct)
    {
        if (http.User.Subject() is not { } subject) return Results.Unauthorized();
        var progress = await sender.Send(new ReadPreviewProgress(workId, subject), ct);
        return progress == null ? ApiProblems.NotFound() : Results.Ok(progress);
    }

    private static async Task<IResult> CompleteAsync(Guid workId, Guid previewId, Guid launchId, CompletionBody body,
        HttpContext http, ISender sender, CancellationToken ct)
    {
        if (http.User.Subject() is not { } subject) return Results.Unauthorized();
        if (body.Outcome != "won")
            return ApiProblems.Invalid("Report a completed challenge with outcome won.");
        var win = await sender.Send(new WinPreview(workId, previewId, launchId, subject), ct);
        return win == null ? ApiProblems.NotFound() : Results.Ok(win);
    }

    private static async Task<IResult> CompleteInWorkAsync(Guid workId, string slug, Guid launchId,
        CompletionBody body, HttpContext http, ISender sender, CancellationToken ct)
    {
        if (http.User.Subject() is not { } subject) return Results.Unauthorized();
        if (slug.Length is < 1 or > 64) return ApiProblems.NotFound();
        if (body.Outcome != "won")
            return ApiProblems.Invalid("Report a completed challenge with outcome won.");
        var win = await sender.Send(new WinInWork(workId, slug, launchId, subject), ct);
        return win == null ? ApiProblems.NotFound() : Results.Ok(win);
    }

    private static IResult Bootstrap(HttpContext http, WorkDeliverySettings delivery) =>
        delivery.TryWorkHost(http.Request.Host.Host, out _)
            ? LaunchPages.Preview(http, delivery)
            : ApiProblems.NotFound();

    private static async Task<IResult> RedeemAsync(RedeemLaunchBody body, HttpContext http,
        WorkDeliverySettings delivery, ISender sender, SubjectRateLimits limits, CancellationToken ct)
    {
        if (!delivery.TryWorkHost(http.Request.Host.Host, out var id)) return ApiProblems.NotFound();
        var found = await sender.Send(new FindPreviewTicket(id, body.Ticket), ct);
        if (found.Value is not { } attempt) return Refuse(found.Outcome, http);
        if (!limits.TryRedeemPreview(RateLimits.Partition(attempt.Subject, http)))
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        var redeemed = await sender.Send(new RedeemPreview(attempt), ct);
        if (redeemed.Value is not { } session) return Refuse(redeemed.Outcome, http);
        http.Response.Headers.CacheControl = "no-store";
        // A challenge learns which round it is and talks to the app. Any other preview is a page of its own.
        if (session.Entry.Challenge)
        {
            http.Response.Headers["X-Ayrport-Preview"] = session.Entry.Slug;
            if (session.Entry.PackageBytes is { } bytes)
                http.Response.Headers["X-Ayrport-Package-Bytes"] = bytes.ToString(CultureInfo.InvariantCulture);
        }
        http.Response.Cookies.Append(Cookie(delivery), session.Token,
            WorkDeliveryEndpoints.SessionCookieOptions(delivery, session.ExpiresAt));
        return Results.NoContent();
    }

    internal static string Cookie(WorkDeliverySettings delivery) =>
        delivery.Scheme == "https" ? "__Host-ayrport-preview" : "ayrport-preview";

    private static IResult Refuse(DeliveryOutcome outcome, HttpContext http) => outcome switch
    {
        DeliveryOutcome.Unavailable => ApiProblems.Problem(503, "delivery-unavailable",
            "Playing is unavailable right now. Try again later."),
        DeliveryOutcome.DownloadLimit => ApiProblems.DownloadLimitReached(),
        DeliveryOutcome.VisitorDownloadLimit => ApiProblems.VisitorDownloadLimitReached(http.User.Subject()),
        _ => ApiProblems.NotFound()
    };
}
