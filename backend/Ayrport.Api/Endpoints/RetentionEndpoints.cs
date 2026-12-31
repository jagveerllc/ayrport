using Ayrport.Api.Auth;
using Ayrport.Application.Retention;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// The studio's side of the retention policy: the notice of what will be removed and when. Editors keep a version with
/// <see cref="DownloadEndpoints"/>. Both have the studio's access (Owners, Admins and Members of the work's workspace, no
/// publishing right needed).
/// </summary>
public static class RetentionEndpoints
{
    public static void MapRetentionEndpoints(this WebApplication app) =>
        app.MapGet("/api/workspaces/{workspaceId}/works/{workId:guid}/retention", async (string workspaceId, Guid workId,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
            await mediator.Send(new GetWorkRetentionQuery(http.User.Subject(), workspaceId, workId), ct) is
                { Outcome: RetentionOutcome.Ok } result ? Results.Ok(result.Value) : ApiProblems.NotFound()).RequireAuthorization();
}
