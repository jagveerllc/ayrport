using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.SignIn;
using System.Data.Common;
using System.Net.WebSockets;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Ayrport.Api.Auth;
using Ayrport.Api.Delivery;
using Ayrport.Api.WorkServices;
using Ayrport.Api.Startup;
using Ayrport.Api.Workspaces;
using Ayrport.Application.WorkServices;
using Ayrport.Application.Common;

namespace Ayrport.Api.Endpoints;

/// <summary>
/// What a running work asks for through the app's player, one request of the format at a time, and the room socket, whose handshake spends a socket ticket
/// (<see cref="FindSocketTicketQuery"/>, <see cref="OpenRoomSocketCommand"/>) before <see cref="WorkRealtimeRelay"/>
/// carries its events.
/// </summary>
public static class WorkServicesEndpoints
{
    public static void MapWorkServicesEndpoints(this WebApplication app)
    {
        app.MapPost("/api/works/{workId:guid}/services", async (Guid workId, Guid? release, bool? test, HttpContext http,
            ISender sender, CancellationToken ct) =>
        {
            if (http.User.Subject() is not { } subject) return ApiProblems.SignInRequired();
            WorkServiceAnswer answer;
            try
            {
                using var body = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: ct);
                var request = body.RootElement;
                if (request.ValueKind != JsonValueKind.Object || !request.TryGetProperty("service", out var service) ||
                    service.ValueKind != JsonValueKind.String || !WorkJson.IsWhole(service))
                    throw WorkServiceRequests.Invalid("Send \"service\" and what it takes as \"with\".");
                if (service.ValueEquals("saves.save"))
                    DeliveryHealth.Track(http, test == true ? DeliveryAction.OwnerPreview : DeliveryAction.Save);
                answer = await sender.Send(new CallWorkServiceCommand(subject, workId, release, test == true, service.GetString(),
                    request.TryGetProperty("with", out var with) ? with : default), ct);
            }
            catch (JsonException) { answer = new(null, WorkServiceRequests.Invalid("The request is no JSON.")); }
            catch (WorkServiceException error) { answer = new(null, error); }
            catch (BadHttpRequestException error) when (error.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                answer = new(null, new WorkServiceException(ServiceErrors.TooLarge, "A request has at most 1,200,000 bytes."));
            }
            return answer.Error is { } problem ? ApiProblems.Problem(problem.Status, problem.Code, problem.Message)
                : Results.Ok(new { result = answer.Result });
        }).RequireAuthorization().LimitWorkServices().WithMetadata(new RequestSizeLimitAttribute(WorkServiceRequests.MaxBytes));

        app.MapGet("/api/works/{workId:guid}/rooms/{roomId:guid}/socket", async (Guid workId, Guid roomId,
            HttpContext http, WorkDeliverySettings settings, IMediator mediator, WorkRealtimeRelay relay,
            SubjectRateLimits limits, ILogger<WorkRealtimeRelay> logger, CancellationToken ct) =>
        {
            // Only the trusted app opens sockets; no OIDC token is put in a URL or sent to a work frame.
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
                    ? await mediator.Send(new FindSocketTicketQuery(token, workId, roomId), ct)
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
            catch (Exception error) when (error is OperationCanceledException or WebSocketException or WorkServiceException)
            { socket.Abort(); }
        }).LimitSocketConnects().WithMetadata(new PrivateInstanceMiddleware.TicketAdmits());
    }
}
