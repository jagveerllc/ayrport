using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Ayrport.Application.Workspaces;
using Ayrport.Api.Auth;
using Ayrport.Application.Publishing;

namespace Ayrport.Api.Endpoints;

public sealed record UpdateReleaseBody(string? Version, string? Notes, string? StateToken = null);

public static class WorkReleaseEndpoints
{
    public static void MapWorkReleaseEndpoints(this WebApplication app)
    {
        var studio = app.MapGroup("/api/workspaces/{workspaceId}/works/{workId:guid}")
            .RequireAuthorization();
        studio.MapGet("/releases", async (string workspaceId, Guid workId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new ListReleasesQuery(http.User.Subject(), workspaceId, workId), ct);
            return StudioProblems.Answer(result);
        }).AllowKeys(AgentScopes.Read);

        studio.MapPatch("/releases/{releaseId:guid}", async (string workspaceId, Guid workId,
            Guid releaseId, UpdateReleaseBody? body, HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new UpdateReleaseDetailsCommand(http.User.Subject(), workspaceId, workId,
                releaseId, body?.Version, body?.Notes, DraftOnly: http.DraftOnly(),
                StateToken: http.User.IsKey() ? body?.StateToken ?? "" : null), ct);
            return StudioProblems.Answer(result);
        }).AllowKeys(AgentScopes.Write);

        studio.MapDelete("/releases/{releaseId:guid}", async (string workspaceId, Guid workId, Guid releaseId,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new DeleteReleaseCommand(http.User.Subject(), workspaceId, workId, releaseId), ct)
                is var outcome && outcome == StudioOutcome.Ok
                    ? Results.Ok(new { status = "deleting" }) : StudioProblems.For(outcome));
    }
}
