using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.SignIn;
using System.Data.Common;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Ayrport.Api.Auth;
using Ayrport.Api.Delivery;
using Ayrport.Api.GameServices;
using Ayrport.Api.Startup;
using Ayrport.Api.Workspaces;
using Ayrport.Application.GameServices;
using Ayrport.Application.Common;

namespace Ayrport.Api.Endpoints;

public sealed record GameServiceRequest(string Method, [property: JsonConverter(typeof(GameJsonConverter))] JsonElement Payload);

/// <summary>
/// Game services: one call through the app's bridge, and the room socket, whose handshake spends a socket ticket
/// (<see cref="FindSocketTicketQuery"/>, <see cref="OpenRoomSocketCommand"/>) before <see cref="GameRealtimeRelay"/>
/// carries its events.
/// </summary>
public static class GameServicesEndpoints
{
    public static void MapGameServicesEndpoints(this WebApplication app)
    {
        app.MapPost("/api/games/{gameId:guid}/services", async (Guid gameId, GameServiceRequest body,
            HttpContext http, IMediator mediator, CancellationToken ct) =>
        {
            var subject = http.User.Subject();
            if (subject is null) return ApiProblems.SignInRequired();
            var result = await mediator.Send(new CallGameServiceCommand(subject, gameId,
                http.Request.Query["preview"] == "true", body.Method, body.Payload), ct);
            return result.IsOk ? Results.Ok(result.Value) : ApiProblems.Problem(result.Status, result.Code!, result.Message!);
        }).RequireAuthorization().LimitGameServices().WithMetadata(new RequestSizeLimitAttribute(8192));

        app.MapGet("/api/games/{gameId:guid}/rooms/{roomId:guid}/socket", async (Guid gameId, Guid roomId,
            HttpContext http, GameDeliverySettings settings, IMediator mediator, GameRealtimeRelay relay,
            SubjectRateLimits limits, ILogger<GameRealtimeRelay> logger, CancellationToken ct) =>
        {
            // Only the trusted app opens sockets; no OIDC token is put in a URL or sent to a game frame.
            if (!http.WebSockets.IsWebSocketRequest || http.Request.Headers.Origin != settings.AppOrigin || !relay.Available)
            { http.Response.StatusCode = 400; return; }
            using var socket = await http.WebSockets.AcceptWebSocketAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var bytes = new byte[128];
                var first = await socket.ReceiveAsync(new ArraySegment<byte>(bytes), timeout.Token);
                if (!first.EndOfMessage || first.MessageType != WebSocketMessageType.Text) { socket.Abort(); return; }
                var token = System.Text.Encoding.UTF8.GetString(bytes, 0, first.Count);
                var ticket = SecretTokens.IsWellFormed(token, "")
                    ? await mediator.Send(new FindSocketTicketQuery(token, gameId, roomId), ct)
                    : null;
                if (ticket is null) { socket.Abort(); return; }
                // The handshake carries no token; its ticket names the player it counts for. Over the limit, the
                // ticket stays unused and the socket closes with a policy violation.
                if (!limits.TryOpenSocket(RateLimits.Partition(ticket.Subject, http)))
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "rate-limited", ct);
                    return;
                }
                if (!await mediator.Send(new OpenRoomSocketCommand(ticket), ct)) { socket.Abort(); return; }
                await relay.Run(socket, ticket, ct);
            }
            catch (Exception error) when (error is DbException or AccountsUnavailableException)
            {
                // The response has already been upgraded. Never retry a possibly spent ticket.
                socket.Abort();
                logger.LogWarning(error, "Room socket handshake failed during an access check.");
            }
            catch (Exception error) when (error is OperationCanceledException or WebSocketException or GameServiceException)
            { socket.Abort(); }
        }).LimitSocketConnects().WithMetadata(new PrivateInstanceMiddleware.TicketAdmits());
    }
}
