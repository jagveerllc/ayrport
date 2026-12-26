using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Players;
using Jagveer.Platform.Runtime.RateLimits;
using MediatR;

namespace Ayrport.Api.Endpoints;

public sealed record SetPlayerNameBody(bool? Shown);

/// <summary>Whether a person shows their name next to their scores (docs/contracts.md, "Player names").</summary>
public static class PlayerNameEndpoints
{
    public static void MapPlayerNameEndpoints(this WebApplication app)
    {
        var mine = app.MapGroup("/api/me/player-name").RequireAuthorization();

        mine.MapGet("", (HttpContext http, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new GetMyPlayerNameQuery(http.User.Subject()!), ct));

        mine.MapPut("", (SetPlayerNameBody? body, HttpContext http, IMediator mediator, CancellationToken ct) =>
            mediator.Send(new SetMyPlayerNameCommand(http.User.Subject()!, body?.Shown), ct)).LimitSensitive();
    }
}
