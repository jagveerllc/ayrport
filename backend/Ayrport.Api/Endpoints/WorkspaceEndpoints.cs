using System.Security.Claims;
using Ayrport.Api.Auth;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Api.Endpoints;

public static class WorkspaceEndpoints
{
    public static void MapWorkspaceEndpoints(this WebApplication app)
    {
        // The caller's workspaces as Accounts lists them. paidThrough is the exclusive end of paid publishing.
        app.MapGet("/api/workspaces", async (HttpContext http, IMediator mediator, CancellationToken ct) =>
                Results.Ok(await mediator.Send(new ListMyWorkspacesQuery(http.User.Subject()!), ct)))
            .RequireAuthorization();
        // A script learns which workspace its key opens, and nothing about the others of its person.
        app.MapGet("/api/api-keys/current", (ClaimsPrincipal user) =>
                user.IsKey() ? Results.Ok(new { WorkspaceId = user.AgentWorkspaceId() }) : Results.Forbid())
            .RequireAuthorization().AllowKeys(AgentScopes.Read);
    }
}
