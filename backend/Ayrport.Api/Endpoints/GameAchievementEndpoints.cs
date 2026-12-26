using Ayrport.Api.Auth;
using Ayrport.Application.GameServices;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Api.Endpoints;

public sealed record SaveAchievementsBody(IReadOnlyList<AchievementInput?>? Achievements, string? StateToken = null);

/// <summary>
/// The studio's achievements (docs/contracts.md, "Achievements"): read by the game's editors, replaced by editors of a
/// workspace that may publish. Anyone else doesn't find them.
/// </summary>
public static class GameAchievementEndpoints
{
    public static void MapGameAchievementEndpoints(this WebApplication app)
    {
        var studio = app.MapGroup("/api/workspaces/{workspaceId}/games/{gameId:guid}/achievements")
            .RequireAuthorization();

        studio.MapGet("", async (string workspaceId, Guid gameId, HttpContext http, IMediator mediator,
            CancellationToken ct) =>
        {
            var result = await mediator.Send(new GetStudioAchievementsQuery(http.User.Subject(), workspaceId, gameId),
                ct);
            return StudioProblems.Answer(result);
        }).AllowKeys(AgentScopes.Read);

        studio.MapPut("", async (string workspaceId, Guid gameId, SaveAchievementsBody? body, HttpContext http,
            IMediator mediator, CancellationToken ct) =>
        {
            var result = await mediator.Send(new SaveAchievementsCommand(http.User.Subject(), workspaceId, gameId,
                body?.Achievements, DraftOnly: http.DraftOnly(), StateToken: body?.StateToken), ct);
            return StudioProblems.Answer(result);
        }).AllowKeys(AgentScopes.Write).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(64 * 1024));
    }
}
