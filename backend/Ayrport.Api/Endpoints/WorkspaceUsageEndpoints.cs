using Ayrport.Api.Auth;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// A workspace's usage against its limits, for its editors (<see cref="GetWorkspaceUsageQuery"/>), and what its files take,
/// for all its members (<see cref="GetFilesUsageQuery"/>).
/// </summary>
public static class WorkspaceUsageEndpoints
{
    public static void MapWorkspaceUsageEndpoints(this WebApplication app)
    {
        app.MapGet("/api/workspaces/{workspaceId}/usage", async (string workspaceId, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
        {
            var usage = await mediator.Send(new GetWorkspaceUsageQuery(http.User.Subject(), workspaceId), ct);
            if (usage is null)
                return ApiProblems.NotFound();
            return Results.Ok(usage);
        }).RequireAuthorization().AllowKeys(AgentScopes.Read);
        app.MapGet("/api/workspaces/{slug}/files/usage", async (string slug, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
            await mediator.Send(new GetFilesUsageQuery(http.User.Subject(), slug), ct) is { } files
                ? Results.Ok(files) : ApiProblems.NotFound()).RequireAuthorization();
    }
}
