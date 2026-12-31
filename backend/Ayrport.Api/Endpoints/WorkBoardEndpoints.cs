using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Publishing;
using Ayrport.Application.WorkServices;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// What a title's file says about boards and achievements, with how many players they have, for the editors of the title's
/// workspace. Only the scores are Ayrport's to change: an editor can empty a board.
/// </summary>
public static class WorkBoardEndpoints
{
    public static void MapWorkBoardEndpoints(this WebApplication app)
    {
        var studio = app.MapGroup("/api/workspaces/{workspaceId}/works/{workId:guid}").RequireAuthorization();

        studio.MapGet("/boards", async (string workspaceId, Guid workId, Guid? release, HttpContext http, ISender sender,
            CancellationToken ct) =>
            StudioProblems.Answer(await sender.Send(new ListStudioBoardsQuery(http.User.Subject(), workspaceId, workId, release), ct)))
            .AllowKeys(AgentScopes.Read);

        studio.MapGet("/achievements", async (string workspaceId, Guid workId, Guid? release, HttpContext http, ISender sender,
            CancellationToken ct) =>
            StudioProblems.Answer(await sender.Send(new ListStudioAchievementsQuery(http.User.Subject(), workspaceId, workId, release), ct)))
            .AllowKeys(AgentScopes.Read);

        // Players lose their scores with it, so no key does it.
        studio.MapDelete("/boards/{board}/scores", async (string workspaceId, Guid workId, string board, HttpContext http,
            ISender sender, CancellationToken ct) =>
            await sender.Send(new ClearBoardCommand(http.User.Subject(), workspaceId, workId, board), ct) is var outcome &&
            outcome == StudioOutcome.Ok ? Results.NoContent() : StudioProblems.For(outcome)).LimitEdits();
    }
}
