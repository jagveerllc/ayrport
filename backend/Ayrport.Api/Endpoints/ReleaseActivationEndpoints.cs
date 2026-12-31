using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Ayrport.Application.Workspaces;
using Ayrport.Api.Auth;
using Ayrport.Application.Publishing;

namespace Ayrport.Api.Endpoints;

public sealed record ActivateReleaseBody(Guid? ReleaseId, string? StateToken = null);

/// <summary>Choosing the release players get (<see cref="ActivateReleaseCommand"/>).</summary>
public static class ReleaseActivationEndpoints
{
    public static void MapReleaseActivationEndpoints(this WebApplication app)
    {
        app.MapPut("/api/workspaces/{workspaceId}/works/{workId:guid}/active-release", async (
            string workspaceId, Guid workId, ActivateReleaseBody? body, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new ActivateReleaseCommand(http.User.Subject(), workspaceId, workId,
                body?.ReleaseId, StateToken: http.User.IsKey() ? body?.StateToken ?? "" : body?.StateToken), ct);
            return StudioProblems.Answer(result);
        }).RequireAuthorization().AllowKeys(AgentScopes.Publish);
    }
}
