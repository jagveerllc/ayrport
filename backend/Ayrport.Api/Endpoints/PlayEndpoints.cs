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
/// Plays (docs/contracts.md, "Plays"): a game's daily plays for its studio, and the signed-in player's recently played games.
/// </summary>
public static class PlayEndpoints
{
    public static void MapPlayEndpoints(this WebApplication app)
    {
        app.MapGet("/api/workspaces/{workspaceId}/games/{gameId:guid}/stats", async (string workspaceId,
            Guid gameId, int? days, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetGamePlayStatsQuery(http.User.Subject(), workspaceId, gameId,
                days ?? 30), ct);
            if (result.Outcome != StudioOutcome.Ok)
                return ApiProblems.NotFound();
            return Results.Ok(result.Value);
        }).RequireAuthorization().AllowKeys(AgentScopes.Read);

        // What the player page says about a play: 204 whether or not it counted.
        app.MapPost("/api/games/{gameId:guid}/launches/{launchId:guid}/report", async (Guid gameId, Guid launchId,
            PlayReportBody body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            await mediator.Send(new ReportPlayCommand(http.User.Subject(), gameId, launchId, body.Source, body.Device,
                body.LoadMilliseconds, body.Seconds, body.Errors), ct);
            return Results.NoContent();
        }).LimitGameServices().WithMetadata(new RequestSizeLimitAttribute(32 * 1024));

        app.MapGet("/api/me/recent-games", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var games = await mediator.Send(new ListRecentGamesQuery(http.User.Subject()), ct);
            if (games is null) return ApiProblems.SignInRequired();
            return Results.Ok(games);
        }).RequireAuthorization().LimitCatalog();
    }
}


/// <summary><c>POST /api/games/{gameId}/launches/{launchId}/report</c>'s body.</summary>
public sealed record PlayReportBody(string? Source, string? Device, int? LoadMilliseconds, int? Seconds,
    IReadOnlyList<ScriptError>? Errors);
