using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;
using Ayrport.Application.Players;
using Ayrport.Application.Common;

namespace Ayrport.Application.WorkServices;

/// <summary>Turn-based rooms (<c>docs/game-services.md</c>, "Turn-based rooms"): their limits.</summary>
public static class WorkRooms
{
    public const int MaxPlayers = 8;

    /// <summary>The messages a room keeps; older ones go as new ones arrive.</summary>
    public const int RetainedMessages = 64;

    /// <summary>Live rooms per work and partition.</summary>
    public const int MaxLiveRooms = 100;

    /// <summary>Live rooms one player created, per work and partition.</summary>
    public const int MaxRoomsPerCreator = 3;

    public const int MaxMessageBytes = 2048;

    /// <summary>Live events one socket may send each second, over time; the relay drops what comes above it.</summary>
    public const int MaxEventsPerSecond = 20;

    /// <summary>
    /// The events a socket may send at once after a quiet moment. A phone network often holds everything for a second or
    /// two and then delivers it together.
    /// </summary>
    public const int EventBurst = 3 * MaxEventsPerSecond;

    /// <summary>A socket that stays above the rate this long is closed.</summary>
    public static readonly TimeSpan FloodLimit = TimeSpan.FromSeconds(10);

    /// <summary>How long a room stays open after a player was last there.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>A room with less time left than this gets its whole <see cref="Lifetime"/> again, so few reads write it.</summary>
    public static readonly TimeSpan LifetimeRenewal = TimeSpan.FromMinutes(50);

    /// <summary>A player is present while they were active this recently.</summary>
    public static readonly TimeSpan Presence = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Reading a room renews the reader's presence at most this often, so polling (once a second, as the docs ask)
    /// reads without writing; every other room method renews it.
    /// </summary>
    public static readonly TimeSpan PresenceRenewal = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan TicketLifetime = TimeSpan.FromSeconds(30);
}

/// <summary>A retained room message.</summary>
public sealed record RoomMessage(long Sequence, string PlayerId, string RequestId, JsonElement Data);

/// <summary>
/// A live room as its members see it: the last message <see cref="Sequence"/>, the first retained one (null: none),
/// the players present (least recently active first) and the retained messages after the reader's cursor.
/// </summary>
public sealed record RoomSnapshot(Guid Id, Guid WorkId, DateTimeOffset ExpiresAt, long Sequence, long? FirstRetained,
    IReadOnlyList<string> Subjects, IReadOnlyList<RoomMessage> Messages);

public enum RoomOutcome { Ok, NotFound, NotJoined, Full, RequestKeyReused, WorkLimit, CreatorLimit }

public interface IWorkRoomStore
{
    /// <summary>
    /// Creates a live room with its creator present, unless the work's partition has
    /// <see cref="WorkRooms.MaxLiveRooms"/> live rooms (<see cref="RoomOutcome.WorkLimit"/>) or the creator
    /// <see cref="WorkRooms.MaxRoomsPerCreator"/> (<see cref="RoomOutcome.CreatorLimit"/>), counted one at a time per
    /// work and partition.
    /// </summary>
    Task<RoomOutcome> CreateAsync(WorkServiceCaller creator, Guid roomId, DateTimeOffset now,
        CancellationToken ct = default);

    /// <summary>
    /// Makes the player present in the live room of their work and partition (renewing their presence when they are
    /// already), unless <see cref="WorkRooms.MaxPlayers"/> others are; then the room from the first message.
    /// </summary>
    Task<(RoomOutcome Outcome, RoomSnapshot? Room)> JoinAsync(WorkServiceCaller caller, Guid roomId,
        DateTimeOffset now, CancellationToken ct = default);

    /// <summary>
    /// The room for a player who joined it, with the messages after <paramref name="after"/>; their presence is
    /// renewed first when it is older than <paramref name="renewAfter"/>. Someone who went quiet without leaving, as
    /// with a locked phone, is back in while there is space.
    /// </summary>
    Task<(RoomOutcome Outcome, RoomSnapshot? Room)> VisitAsync(WorkServiceCaller caller, Guid roomId, long after,
        DateTimeOffset now, TimeSpan renewAfter, CancellationToken ct = default);

    /// <summary>
    /// Appends the message of a player who joined (present again, as for a visit) and keeps the last
    /// <see cref="WorkRooms.RetainedMessages"/>, serialized per room; a retained message of theirs with the same
    /// request id is the same message again when its data has the same JSON text, and <see cref="RoomOutcome.RequestKeyReused"/>
    /// otherwise. Then the room from the first message.
    /// </summary>
    Task<(RoomOutcome Outcome, RoomSnapshot? Room)> SendAsync(WorkServiceCaller caller, Guid roomId,
        string requestId, JsonElement data, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>The player leaves: only joining lets them back in.</summary>
    Task<RoomOutcome> LeaveAsync(WorkServiceCaller caller, Guid roomId, DateTimeOffset now,
        CancellationToken ct = default);

    /// <summary>The player is present in the live room of their work and partition.</summary>
    Task<bool> IsPresentAsync(WorkServiceCaller caller, Guid roomId, DateTimeOffset now,
        CancellationToken ct = default);

    /// <summary>Records a socket ticket (by its hash) for a player of the room, until <paramref name="expiresAt"/>.</summary>
    Task AddTicketAsync(string hash, WorkServiceCaller caller, Guid roomId, DateTimeOffset expiresAt,
        CancellationToken ct = default);
}

public sealed record RoomPlayerView(string PlayerId);

public sealed record RoomMessageView(long Sequence, string PlayerId,
    [property: JsonConverter(typeof(WorkJsonConverter))] JsonElement Data);

public sealed record RoomView(Guid RoomId, DateTimeOffset ExpiresAt, int MaxPlayers, long Cursor, bool ResetRequired,
    IReadOnlyList<RoomPlayerView> Players, IReadOnlyList<RoomMessageView> Messages)
{
    /// <summary>The room as a member reads it after <paramref name="after"/>.</summary>
    public static RoomView Of(RoomSnapshot room, long after) => new(room.Id, room.ExpiresAt, WorkRooms.MaxPlayers,
        room.Sequence, room.FirstRetained is { } first && after < first - 1,
        room.Subjects.Select(s => new RoomPlayerView(WorkPlayerIds.For(room.WorkId, s))).ToList(),
        room.Messages.Where(m => m.Sequence > after).Select(m => new RoomMessageView(m.Sequence, m.PlayerId, m.Data))
            .ToList());
}

public sealed record LeftRoomView(bool Left);

public sealed record SocketTicketView(string Ticket);

internal static class RoomProblems
{
    public static WorkServiceException For(RoomOutcome outcome) => outcome switch
    {
        RoomOutcome.NotFound => new(404, "room-not-found", "Room unavailable."),
        RoomOutcome.NotJoined => new(404, "room-not-found", "Join the room first."),
        RoomOutcome.Full => new(409, "room-full", "Room has eight players."),
        RoomOutcome.RequestKeyReused => new(409, "request-key-reused", "Message request ID was reused."),
        RoomOutcome.WorkLimit => new(409, "room-limit", "All rooms are full. Try again in a few minutes."),
        RoomOutcome.CreatorLimit => new(409, "room-limit", $"You already have {WorkRooms.MaxRoomsPerCreator} rooms " +
            "open. Each closes an hour after a player was last there."),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome))
    };

    public static RoomSnapshot Require((RoomOutcome Outcome, RoomSnapshot? Room) result) =>
        result.Outcome == RoomOutcome.Ok ? result.Room! : throw For(result.Outcome);
}

/// <summary><c>createRoom</c>: a new room with the player in it.</summary>
public sealed record CreateRoomCommand(WorkServiceCaller Caller) : IRequest<RoomView>;

public sealed class CreateRoomCommandHandler(IWorkRoomStore rooms, TimeProvider clock)
    : IRequestHandler<CreateRoomCommand, RoomView>
{
    public async Task<RoomView> Handle(CreateRoomCommand request, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var id = Guid.NewGuid();
        var outcome = await rooms.CreateAsync(request.Caller, id, now, cancellationToken);
        return outcome == RoomOutcome.Ok
            ? RoomView.Of(new RoomSnapshot(id, request.Caller.WorkId, now + WorkRooms.Lifetime, 0, null,
                [request.Caller.Subject], []), 0)
            : throw RoomProblems.For(outcome);
    }
}

/// <summary><c>joinRoom</c>: the player joins a room by its id (or renews their presence in it).</summary>
public sealed record JoinRoomCommand(WorkServiceCaller Caller, Guid RoomId) : IRequest<RoomView>;

public sealed class JoinRoomCommandHandler(IWorkRoomStore rooms, TimeProvider clock)
    : IRequestHandler<JoinRoomCommand, RoomView>
{
    public async Task<RoomView> Handle(JoinRoomCommand request, CancellationToken cancellationToken) =>
        RoomView.Of(RoomProblems.Require(await rooms.JoinAsync(request.Caller, request.RoomId, clock.GetUtcNow(),
            cancellationToken)), 0);
}

/// <summary>
/// <c>readRoom</c>: the room and its messages after the cursor, for a player who joined it. Polling it doesn't write:
/// presence is renewed at most every <see cref="WorkRooms.PresenceRenewal"/>.
/// </summary>
public sealed record ReadRoomCommand(WorkServiceCaller Caller, Guid RoomId, long? After) : IRequest<RoomView>;

public sealed class ReadRoomCommandHandler(IWorkRoomStore rooms, TimeProvider clock)
    : IRequestHandler<ReadRoomCommand, RoomView>
{
    public async Task<RoomView> Handle(ReadRoomCommand request, CancellationToken cancellationToken)
    {
        var after = request.After ?? 0;
        var room = RoomProblems.Require(await rooms.VisitAsync(request.Caller, request.RoomId, after,
            clock.GetUtcNow(), WorkRooms.PresenceRenewal, cancellationToken));
        if (after > room.Sequence)
            throw WorkServiceMethods.InvalidCursor();
        return RoomView.Of(room, after);
    }
}

/// <summary><c>sendMessage</c>: a durable message to the room (retried safely with the same request id).</summary>
public sealed record SendRoomMessageCommand(WorkServiceCaller Caller, Guid RoomId, string RequestId, JsonElement Data)
    : IRequest<RoomView>;

public sealed class SendRoomMessageCommandHandler(IWorkRoomStore rooms, TimeProvider clock)
    : IRequestHandler<SendRoomMessageCommand, RoomView>
{
    public async Task<RoomView> Handle(SendRoomMessageCommand request, CancellationToken cancellationToken) =>
        RoomView.Of(RoomProblems.Require(await rooms.SendAsync(request.Caller, request.RoomId, request.RequestId,
            request.Data, clock.GetUtcNow(), cancellationToken)), 0);
}

/// <summary><c>leaveRoom</c>: the player leaves the room.</summary>
public sealed record LeaveRoomCommand(WorkServiceCaller Caller, Guid RoomId) : IRequest<LeftRoomView>;

public sealed class LeaveRoomCommandHandler(IWorkRoomStore rooms, TimeProvider clock)
    : IRequestHandler<LeaveRoomCommand, LeftRoomView>
{
    public async Task<LeftRoomView> Handle(LeaveRoomCommand request, CancellationToken cancellationToken)
    {
        var outcome = await rooms.LeaveAsync(request.Caller, request.RoomId, clock.GetUtcNow(), cancellationToken);
        return outcome == RoomOutcome.Ok ? new LeftRoomView(true) : throw RoomProblems.For(outcome);
    }
}

/// <summary>
/// <c>socketTicket</c> (the app's own, never the work's): a single-use ticket for the room's socket, valid for
/// <see cref="WorkRooms.TicketLifetime"/>, for a player who joined it (whose presence it renews).
/// </summary>
public sealed record CreateSocketTicketCommand(WorkServiceCaller Caller, Guid RoomId) : IRequest<SocketTicketView>;

public sealed class CreateSocketTicketCommandHandler(IWorkRoomStore rooms, TimeProvider clock)
    : IRequestHandler<CreateSocketTicketCommand, SocketTicketView>
{
    public async Task<SocketTicketView> Handle(CreateSocketTicketCommand request, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        RoomProblems.Require(await rooms.VisitAsync(request.Caller, request.RoomId, long.MaxValue, now, TimeSpan.Zero,
            cancellationToken));
        var token = SecretTokens.Create("");
        await rooms.AddTicketAsync(SecretTokens.Hash(token), request.Caller, request.RoomId,
            now + WorkRooms.TicketLifetime, cancellationToken);
        return new SocketTicketView(token);
    }
}

/// <summary>Whether a player may still play the work and is present in the room: how live sockets stay open.</summary>
public static class WorkRoomMembership
{
    /// <summary>False when they aren't present; lost access to the work is the services' 404 refusal.</summary>
    public static async Task<bool> IsMemberAsync(IWorkServiceAccess access, IWorkRoomStore rooms, TimeProvider clock,
        WorkServiceCaller caller, Guid roomId, CancellationToken ct)
    {
        await access.RequireAsync(caller, ct);
        return await rooms.IsPresentAsync(caller, roomId, clock.GetUtcNow(), ct);
    }
}

/// <summary>A live socket's periodic check (<c>WorkRealtimeRelay</c>): access and presence, without a heartbeat.</summary>
public sealed record IsRoomMemberQuery(WorkServiceCaller Caller, Guid RoomId) : IRequest<bool>;

public sealed class IsRoomMemberQueryHandler(IWorkServiceAccess access, IWorkRoomStore rooms, TimeProvider clock)
    : IRequestHandler<IsRoomMemberQuery, bool>
{
    public Task<bool> Handle(IsRoomMemberQuery request, CancellationToken cancellationToken) =>
        WorkRoomMembership.IsMemberAsync(access, rooms, clock, request.Caller, request.RoomId, cancellationToken);
}

/// <summary>
/// A live socket's heartbeat: a full check that also keeps the player present, as a read of the room would. False
/// (or the services' refusal) ends the socket.
/// </summary>
public sealed record RoomHeartbeatCommand(WorkServiceCaller Caller, Guid RoomId) : IRequest<bool>;

public sealed class RoomHeartbeatCommandHandler(IWorkServiceAccess access, IWorkRoomStore rooms, TimeProvider clock)
    : IRequestHandler<RoomHeartbeatCommand, bool>
{
    public async Task<bool> Handle(RoomHeartbeatCommand request, CancellationToken cancellationToken)
    {
        await access.RequireAsync(request.Caller, cancellationToken);
        var (outcome, _) = await rooms.VisitAsync(request.Caller, request.RoomId, long.MaxValue, clock.GetUtcNow(),
            WorkRooms.PresenceRenewal, cancellationToken);
        return outcome == RoomOutcome.Ok;
    }
}
