using Ayrport.Api.Auth;
using Ayrport.Api.Startup;
using Ayrport.Application.Players;
using MediatR;

namespace Ayrport.Api.Endpoints;

public sealed record SetWorkNameBody(bool? Shown);

/// <summary>Whether a title may know and show who a person is (docs/contracts.md, "Player names").</summary>
public static class PlayerNameEndpoints
{
    public static void MapPlayerNameEndpoints(this WebApplication app)
    {
        app.MapPut("/api/works/{workId:guid}/name", async (Guid workId, SetWorkNameBody? body, HttpContext http, ISender sender,
            CancellationToken ct) =>
            await sender.Send(new SetWorkNameCommand(http.User.Subject()!, workId, body?.Shown), ct) is { } name
                ? Results.Ok(name) : ApiProblems.NotFound()).RequireAuthorization().LimitPlayerData();

        app.MapDelete("/api/me/names", async (HttpContext http, ISender sender, CancellationToken ct) =>
        {
            await sender.Send(new HideMyNameCommand(http.User.Subject()!), ct);
            return Results.NoContent();
        }).RequireAuthorization().LimitPlayerData();
    }
}
