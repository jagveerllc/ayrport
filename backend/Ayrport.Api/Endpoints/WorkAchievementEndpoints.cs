using Ayrport.Api.Auth;
using Ayrport.Application.WorkServices;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Api.Endpoints;

public sealed record SaveAchievementsBody(IReadOnlyList<AchievementInput?>? Achievements, string? StateToken = null);

/// <summary>
/// The studio's achievements (docs/contracts.md, "Achievements"): read by the work's editors, replaced by editors of a
/// workspace that may publish. Anyone else doesn't find them.
/// </summary>
public static class WorkAchievementEndpoints
{
    public static void MapWorkAchievementEndpoints(this WebApplication app)
    {
        var studio = app.MapGroup("/api/workspaces/{workspaceId}/works/{workId:guid}/achievements")
            .RequireAuthorization();

        studio.MapGet("", async (string workspaceId, Guid workId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetStudioAchievementsQuery(http.User.Subject(), workspaceId, workId),
                ct);
            return StudioProblems.Answer(result);
        }).AllowKeys(AgentScopes.Read);

        studio.MapPut("", async (string workspaceId, Guid workId, SaveAchievementsBody? body, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new SaveAchievementsCommand(http.User.Subject(), workspaceId, workId,
                body?.Achievements, DraftOnly: http.DraftOnly(), StateToken: body?.StateToken), ct);
            return StudioProblems.Answer(result);
        }).AllowKeys(AgentScopes.Write).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(64 * 1024));
    }
}
