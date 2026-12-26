using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Ayrport.Application.Access;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using Ayrport.Application.Common;

namespace Ayrport.Application.GameServices;

/// <summary>A game-service refusal: its HTTP status, stable code and message, as the call answers it.</summary>
public sealed class GameServiceException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

/// <summary>Who a game-service call is for: the game, the signed-in player and the partition (publisher preview).</summary>
public sealed record GameServiceCaller(Guid GameId, string Subject, bool Preview)
{
    /// <summary>The player's pseudonym in this game (<see cref="GamePlayerIds"/>): what games and other players see.</summary>
    public string PlayerId => GamePlayerIds.For(GameId, Subject);
}

/// <summary>A game-service call's answer: the method's result, or the problem it was refused with.</summary>
public sealed record GameServiceCall(object? Value, int Status = 200, string? Code = null, string? Message = null)
{
    public bool IsOk => Code is null;

    public static GameServiceCall Ok(object value) => new(value);

    public static GameServiceCall Failed(int status, string code, string message) => new(null, status, code, message);
}

/// <summary>The access check every game-service method starts with.</summary>
public interface IGameServiceAccess
{
    /// <summary>
    /// The player may play (or, with <see cref="GameServiceCaller.Preview"/>, preview) the game now; otherwise a
    /// 404 <c>not-found</c> refusal, whatever the reason.
    /// </summary>
    Task RequireAsync(GameServiceCaller caller, CancellationToken ct = default);
}

/// <summary>The game's access rules (<see cref="GameReadService"/>), as game services apply them.</summary>
public sealed class GameServiceAccess(GameReadService access) : IGameServiceAccess
{
    public async Task RequireAsync(GameServiceCaller caller, CancellationToken ct = default)
    {
        if ((await access.ReadAsync(caller.GameId, caller.Subject, caller.Preview, ct)).Game?.Kind != PublicationKinds.Game)
            throw new GameServiceException(404, "not-found", "Game unavailable.");
    }
}

/// <summary>A live socket ticket: one room of one game, for one player, until it is redeemed or expires.</summary>
public sealed record SocketTicket(string Hash, Guid GameId, Guid RoomId, string Subject, bool Preview,
    DateTimeOffset CheckedAt);

public interface ISocketTicketStore
{
    /// <summary>The ticket with this hash for the room, unexpired at <paramref name="now"/>.</summary>
    Task<SocketTicket?> FindAsync(string hash, Guid gameId, Guid roomId, DateTimeOffset now,
        CancellationToken ct = default);

    /// <summary>Deletes the unexpired ticket; true only for the one request that did.</summary>
    Task<bool> RedeemAsync(string hash, DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>
/// <c>POST /api/games/{gameId}/services</c>: one game-service call by a signed-in player (the endpoint answers 401
/// before anything else). Game services (<c>docs/game-services.md</c>): saves aside, the methods a game calls through
/// the app's bridge. The game's access check for the player comes first, then <see cref="GameServiceMethods"/> reads
/// the method's payload into its own request, whose handler applies the method's rules.
/// </summary>
public sealed record CallGameServiceCommand(string Subject, Guid GameId, bool Preview, string Method,
    JsonElement Payload) : IRequest<GameServiceCall>;

public sealed class CallGameServiceCommandHandler(IGameServiceAccess access, IMediator mediator)
    : IRequestHandler<CallGameServiceCommand, GameServiceCall>
{
    public async Task<GameServiceCall> Handle(CallGameServiceCommand request, CancellationToken cancellationToken)
    {
        var caller = new GameServiceCaller(request.GameId, request.Subject, request.Preview);
        try
        {
            await access.RequireAsync(caller, cancellationToken);
            var call = Read(caller, request);
            return GameServiceCall.Ok((await mediator.Send(call, cancellationToken))!);
        }
        catch (GameServiceException error)
        {
            return GameServiceCall.Failed(error.Status, error.Code, error.Message);
        }
    }

    private static IBaseRequest Read(GameServiceCaller caller, CallGameServiceCommand request)
    {
        try
        {
            return GameServiceMethods.Read(caller, request.Method, request.Payload);
        }
        catch (InvalidOperationException)
        {
            // The name of a field, or an id, with half of an emoji in it: no .NET string can be read from that.
            throw new GameServiceException(400, "invalid-request", "Names and ids must be whole text.");
        }
    }
}

/// <summary>
/// The first step of a room socket's handshake: the live ticket the socket's first message names, for this game and
/// room. Null when there is none (expired, used, or another room's). The endpoint then counts the handshake against
/// the ticket's player before <see cref="OpenRoomSocketCommand"/> spends it.
/// </summary>
public sealed record FindSocketTicketQuery(string Token, Guid GameId, Guid RoomId) : IRequest<SocketTicket?>;

public sealed class FindSocketTicketQueryHandler(ISocketTicketStore tickets, TimeProvider clock)
    : IRequestHandler<FindSocketTicketQuery, SocketTicket?>
{
    public Task<SocketTicket?> Handle(FindSocketTicketQuery request, CancellationToken cancellationToken) =>
        tickets.FindAsync(SecretTokens.Hash(request.Token), request.GameId, request.RoomId, clock.GetUtcNow(),
            cancellationToken);
}

/// <summary>
/// Spends the ticket (single use, still unexpired as of when it was found) and checks that its player may still play
/// the game and is present in the room. False ends the handshake.
/// </summary>
public sealed record OpenRoomSocketCommand(SocketTicket Ticket) : IRequest<bool>;

public sealed class OpenRoomSocketCommandHandler(ISocketTicketStore tickets, IGameServiceAccess access,
    IGameRoomStore rooms, TimeProvider clock) : IRequestHandler<OpenRoomSocketCommand, bool>
{
    public async Task<bool> Handle(OpenRoomSocketCommand request, CancellationToken cancellationToken)
    {
        var ticket = request.Ticket;
        return await tickets.RedeemAsync(ticket.Hash, ticket.CheckedAt, cancellationToken) &&
            await GameRoomMembership.IsMemberAsync(access, rooms, clock,
                new GameServiceCaller(ticket.GameId, ticket.Subject, ticket.Preview), ticket.RoomId,
                cancellationToken);
    }
}
