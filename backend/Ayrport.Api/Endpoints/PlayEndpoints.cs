using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Plays;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// Plays (docs/contracts.md, "Plays"): a work's daily plays for its studio, and the signed-in player's recently played works.
/// </summary>
public static class PlayEndpoints
{
    public static void MapPlayEndpoints(this WebApplication app)
    {
        app.MapGet("/api/workspaces/{workspaceId}/works/{workId:guid}/stats", async (string workspaceId,
            Guid workId, int? days, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetWorkPlayStatsQuery(http.User.Subject(), workspaceId, workId,
                days ?? 30), ct);
            if (result.Outcome != StudioOutcome.Ok)
                return ApiProblems.NotFound();
            return Results.Ok(result.Value);
        }).RequireAuthorization().AllowKeys(AgentScopes.Read);

        // What the player page says about a play: 204 whether or not it counted.
        app.MapPost("/api/works/{workId:guid}/launches/{launchId:guid}/report", async (Guid workId, Guid launchId,
            PlayReportBody body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            await mediator.Send(new ReportPlayCommand(http.User.Subject(), workId, launchId, body.Source, body.Device,
                body.LoadMilliseconds, body.Seconds, body.Errors), ct);
            return Results.NoContent();
        }).LimitWorkServices().WithMetadata(new RequestSizeLimitAttribute(32 * 1024));

        app.MapGet("/api/me/recent-works", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var works = await mediator.Send(new ListRecentWorksQuery(http.User.Subject()), ct);
            if (works is null) return ApiProblems.SignInRequired();
            return Results.Ok(works);
        }).RequireAuthorization().LimitCatalog();
    }
}


/// <summary><c>POST /api/works/{workId}/launches/{launchId}/report</c>'s body.</summary>
public sealed record PlayReportBody(string? Source, string? Device, int? LoadMilliseconds, int? Seconds,
    IReadOnlyList<ScriptError>? Errors);
