using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Ayrport.Application.Access;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using Ayrport.Application.Common;

namespace Ayrport.Application.WorkServices;

/// <summary>A work-service refusal: its HTTP status, stable code and message, as the call answers it.</summary>
public sealed class WorkServiceException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

/// <summary>Who a work-service call is for: the work, the signed-in player and the partition (publisher preview).</summary>
public sealed record WorkServiceCaller(Guid WorkId, string Subject, bool Preview)
{
    /// <summary>The player's pseudonym in this work (<see cref="WorkPlayerIds"/>): what works and other players see.</summary>
    public string PlayerId => WorkPlayerIds.For(WorkId, Subject);
}

/// <summary>A work-service call's answer: the method's result, or the problem it was refused with.</summary>
public sealed record WorkServiceCall(object? Value, int Status = 200, string? Code = null, string? Message = null)
{
    public bool IsOk => Code is null;

    public static WorkServiceCall Ok(object value) => new(value);

    public static WorkServiceCall Failed(int status, string code, string message) => new(null, status, code, message);
}

/// <summary>The access check every work-service method starts with.</summary>
public interface IWorkServiceAccess
{
    /// <summary>
    /// The player may play (or, with <see cref="WorkServiceCaller.Preview"/>, preview) the work now; otherwise a
    /// 404 <c>not-found</c> refusal, whatever the reason.
    /// </summary>
    Task RequireAsync(WorkServiceCaller caller, CancellationToken ct = default);
}

/// <summary>The work's access rules (<see cref="WorkReadService"/>), as work services apply them.</summary>
public sealed class WorkServiceAccess(WorkReadService access) : IWorkServiceAccess
{
    public async Task RequireAsync(WorkServiceCaller caller, CancellationToken ct = default)
    {
        if ((await access.ReadAsync(caller.WorkId, caller.Subject, caller.Preview, ct)).Work is null)
            throw new WorkServiceException(404, "not-found", "Game unavailable.");
    }
}

/// <summary>A live socket ticket: one room of one work, for one player, until it is redeemed or expires.</summary>
public sealed record SocketTicket(string Hash, Guid WorkId, Guid RoomId, string Subject, bool Preview,
    DateTimeOffset CheckedAt);

public interface ISocketTicketStore
{
    /// <summary>The ticket with this hash for the room, unexpired at <paramref name="now"/>.</summary>
    Task<SocketTicket?> FindAsync(string hash, Guid workId, Guid roomId, DateTimeOffset now,
        CancellationToken ct = default);

    /// <summary>Deletes the unexpired ticket; true only for the one request that did.</summary>
    Task<bool> RedeemAsync(string hash, DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>
/// <c>POST /api/works/{workId}/services</c>: one work-service call by a signed-in player (the endpoint answers 401
/// before anything else). Work services (<c>docs/game-services.md</c>): saves aside, the methods a work calls through
/// the app's bridge. The work's access check for the player comes first, then <see cref="WorkServiceMethods"/> reads
/// the method's payload into its own request, whose handler applies the method's rules.
/// </summary>
public sealed record CallWorkServiceCommand(string Subject, Guid WorkId, bool Preview, string Method,
    JsonElement Payload) : IRequest<WorkServiceCall>;

public sealed class CallWorkServiceCommandHandler(IWorkServiceAccess access, IMediator mediator)
    : IRequestHandler<CallWorkServiceCommand, WorkServiceCall>
{
    public async Task<WorkServiceCall> Handle(CallWorkServiceCommand request, CancellationToken cancellationToken)
    {
        var caller = new WorkServiceCaller(request.WorkId, request.Subject, request.Preview);
        try
        {
            await access.RequireAsync(caller, cancellationToken);
            var call = Read(caller, request);
            return WorkServiceCall.Ok((await mediator.Send(call, cancellationToken))!);
        }
        catch (WorkServiceException error)
        {
            return WorkServiceCall.Failed(error.Status, error.Code, error.Message);
        }
    }

    private static IBaseRequest Read(WorkServiceCaller caller, CallWorkServiceCommand request)
    {
        try
        {
            return WorkServiceMethods.Read(caller, request.Method, request.Payload);
        }
        catch (InvalidOperationException)
        {
            // The name of a field, or an id, with half of an emoji in it: no .NET string can be read from that.
            throw new WorkServiceException(400, "invalid-request", "Names and ids must be whole text.");
        }
    }
}

/// <summary>
/// The first step of a room socket's handshake: the live ticket the socket's first message names, for this work and
/// room. Null when there is none (expired, used, or another room's). The endpoint then counts the handshake against
/// the ticket's player before <see cref="OpenRoomSocketCommand"/> spends it.
/// </summary>
public sealed record FindSocketTicketQuery(string Token, Guid WorkId, Guid RoomId) : IRequest<SocketTicket?>;

public sealed class FindSocketTicketQueryHandler(ISocketTicketStore tickets, TimeProvider clock)
    : IRequestHandler<FindSocketTicketQuery, SocketTicket?>
{
    public Task<SocketTicket?> Handle(FindSocketTicketQuery request, CancellationToken cancellationToken) =>
        tickets.FindAsync(SecretTokens.Hash(request.Token), request.WorkId, request.RoomId, clock.GetUtcNow(),
            cancellationToken);
}

/// <summary>
/// Spends the ticket (single use, still unexpired as of when it was found) and checks that its player may still play
/// the work and is present in the room. False ends the handshake.
/// </summary>
public sealed record OpenRoomSocketCommand(SocketTicket Ticket) : IRequest<bool>;

public sealed class OpenRoomSocketCommandHandler(ISocketTicketStore tickets, IWorkServiceAccess access,
    IWorkRoomStore rooms, TimeProvider clock) : IRequestHandler<OpenRoomSocketCommand, bool>
{
    public async Task<bool> Handle(OpenRoomSocketCommand request, CancellationToken cancellationToken)
    {
        var ticket = request.Ticket;
        return await tickets.RedeemAsync(ticket.Hash, ticket.CheckedAt, cancellationToken) &&
            await WorkRoomMembership.IsMemberAsync(access, rooms, clock,
                new WorkServiceCaller(ticket.WorkId, ticket.Subject, ticket.Preview), ticket.RoomId,
                cancellationToken);
    }
}
