using Ayrport.Api.Auth;
using Ayrport.Application.WorkServices;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Api.Endpoints;

public sealed record SaveBoardBody(string? Title, string? Order, string? Format, int? Decimals);

/// <summary>
/// The studio's scoreboards (docs/contracts.md, "Scoreboards"): list a work's boards and set or delete one, for the editors of
/// the work's workspace (any role but Viewer; anyone else is not found).
/// </summary>
public static class WorkBoardEndpoints
{
    public static void MapWorkBoardEndpoints(this WebApplication app)
    {
        var studio = app.MapGroup("/api/workspaces/{workspaceId}/works/{workId:guid}/boards").RequireAuthorization();

        studio.MapGet("", async (string workspaceId, Guid workId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListStudioBoardsQuery(http.User.Subject(), workspaceId, workId), ct);
            return StudioProblems.Answer(result);
        }).AllowKeys(AgentScopes.Read);

        studio.MapPut("/{board}", async (string workspaceId, Guid workId, string board, SaveBoardBody? body,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            if (body is null)
                return ApiProblems.Invalid("Send order and format.");
            var result = await mediator.Send(new SaveBoardCommand(http.User.Subject(), workspaceId, workId, board,
                body.Title, body.Order, body.Format, body.Decimals ?? 0, DraftOnly: http.DraftOnly()), ct);
            return StudioProblems.Answer(result);
        }).AllowKeys(AgentScopes.Write);

        // Deleting a board also deletes player scores. Keep it interactive.
        studio.MapDelete("/{board}", async (string workspaceId, Guid workId, string board, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new DeleteBoardCommand(http.User.Subject(), workspaceId, workId, board), ct)
                is var outcome && outcome == StudioOutcome.Ok ? Results.NoContent() : StudioProblems.For(outcome));
    }
}
