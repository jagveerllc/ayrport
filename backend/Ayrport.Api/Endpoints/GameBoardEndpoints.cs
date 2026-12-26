using Ayrport.Api.Auth;
using Ayrport.Application.GameServices;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Api.Endpoints;

public sealed record SaveBoardBody(string? Title, string? Order, string? Format, int? Decimals);

/// <summary>
/// The studio's scoreboards (docs/contracts.md, "Scoreboards"): list a game's boards and set or delete one, for the editors of
/// the game's workspace (any role but Viewer; anyone else is not found).
/// </summary>
public static class GameBoardEndpoints
{
    public static void MapGameBoardEndpoints(this WebApplication app)
    {
        var studio = app.MapGroup("/api/workspaces/{workspaceId}/games/{gameId:guid}/boards").RequireAuthorization();

        studio.MapGet("", async (string workspaceId, Guid gameId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListStudioBoardsQuery(http.User.Subject(), workspaceId, gameId), ct);
            return StudioProblems.Answer(result);
        }).AllowKeys(AgentScopes.Read);

        studio.MapPut("/{board}", async (string workspaceId, Guid gameId, string board, SaveBoardBody? body,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            if (body is null)
                return ApiProblems.Invalid("Send order and format.");
            var result = await mediator.Send(new SaveBoardCommand(http.User.Subject(), workspaceId, gameId, board,
                body.Title, body.Order, body.Format, body.Decimals ?? 0, DraftOnly: http.DraftOnly()), ct);
            return StudioProblems.Answer(result);
        }).AllowKeys(AgentScopes.Write);

        // Deleting a board also deletes player scores. Keep it interactive.
        studio.MapDelete("/{board}", async (string workspaceId, Guid gameId, string board, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new DeleteBoardCommand(http.User.Subject(), workspaceId, gameId, board), ct)
                is var outcome && outcome == StudioOutcome.Ok ? Results.NoContent() : StudioProblems.For(outcome));
    }
}
