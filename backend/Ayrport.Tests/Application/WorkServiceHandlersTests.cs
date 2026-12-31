using System.Text.Json;
using Ayrport.Application.Common;
using Ayrport.Application.WorkServices;
using Ayrport.Application.Players;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Tests.Application;

/// <summary>
/// Work-service calls and the room socket's handshake (D5): a call checks access, then reads its method's payload into
/// that method's own request; a ticket is found for its own room, unexpired, spent once, and opens a socket only for a
/// player who may still play and is in the room.
/// </summary>
public sealed class WorkServiceHandlersTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid WorkId = Guid.NewGuid();
    private static readonly Guid RoomId = Guid.NewGuid();

    [Fact]
    public async Task A_call_checks_access_then_sends_its_methods_own_request()
    {
        var access = new FakeAccess();
        var mediator = new FakeMediator();
        var payload = JsonSerializer.SerializeToElement(new { board = "main" });

        var call = await new CallWorkServiceCommandHandler(access, mediator).Handle(
            new CallWorkServiceCommand("player", WorkId, true, "leaderboard", payload), CancellationToken.None);

        Assert.True(call.IsOk);
        Assert.Same(mediator.Answer, call.Value);
        Assert.Equal([new WorkServiceCaller(WorkId, "player", true)], access.Checks);
        Assert.Equal(new GetLeaderboardQuery(new WorkServiceCaller(WorkId, "player", true), "main"),
            Assert.Single(mediator.Sent));
        var failed = WorkServiceCall.Failed(409, "room-full", "Full.");
        Assert.Equal((false, 409, "room-full", "Full."), (failed.IsOk, failed.Status, failed.Code, failed.Message));
    }

    [Fact]
    public async Task A_call_without_access_is_not_found_before_its_payload_is_read()
    {
        var access = new FakeAccess { Allowed = false };
        var mediator = new FakeMediator();

        var call = await new CallWorkServiceCommandHandler(access, mediator).Handle(
            new CallWorkServiceCommand("player", WorkId, false, "teleport", JsonSerializer.SerializeToElement(1)),
            CancellationToken.None);

        Assert.Equal((404, "not-found", "Game unavailable."), (call.Status, call.Code, call.Message));
        Assert.Empty(mediator.Sent);
    }

    [Theory]
    [InlineData("teleport", "{}", 400, "unsupported-method")]
    [InlineData("getPlayer", "{\"x\":1}", 400, "invalid-request")]
    [InlineData("getPlayer", "[]", 400, "invalid-request")]
    [InlineData("submitScore", "{\"board\":\"bad board\",\"score\":1}", 400, "invalid-board")]
    [InlineData("submitScore", "{\"board\":\"main\",\"score\":\"x\"}", 400, "invalid-score")]
    [InlineData("submitScore", "{\"board\":\"main\",\"score\":1.5}", 400, "invalid-score")]
    [InlineData("submitScore", "{\"board\":\"main\",\"score\":1e13}", 400, "invalid-score")]
    [InlineData("updatePreferences", "{}", 400, "invalid-preferences")]
    [InlineData("updatePreferences", "{\"patch\":{\"a\":{\"b\":1}}}", 400, "invalid-preferences")]
    [InlineData("joinRoom", "{\"roomId\":\"not-a-guid\"}", 400, "invalid-request")]
    [InlineData("readRoom", "{\"roomId\":\"00000000-0000-0000-0000-000000000001\",\"after\":-1}", 400,
        "invalid-cursor")]
    [InlineData("readRoom", "{\"roomId\":\"00000000-0000-0000-0000-000000000001\",\"after\":\"1\"}", 400,
        "invalid-cursor")]
    [InlineData("sendMessage", "{\"roomId\":\"00000000-0000-0000-0000-000000000001\",\"requestId\":\"m\",\"data\":[1]}",
        400, "invalid-message")]
    [InlineData("sendMessage", "{\"roomId\":\"00000000-0000-0000-0000-000000000001\",\"data\":{}}", 400,
        "invalid-request")]
    public async Task A_payload_its_method_does_not_accept_is_refused_before_any_data_is_read(string method,
        string payload, int status, string code)
    {
        var mediator = new FakeMediator();

        var call = await new CallWorkServiceCommandHandler(new FakeAccess(), mediator).Handle(
            new CallWorkServiceCommand("player", WorkId, false, method, JsonDocument.Parse(payload).RootElement),
            CancellationToken.None);

        Assert.Equal((status, code), (call.Status, call.Code));
        Assert.Empty(mediator.Sent);
    }

    [Fact]
    public void Every_method_reads_into_its_own_request()
    {
        var caller = new WorkServiceCaller(WorkId, "player", false);
        IBaseRequest Read(string method, object payload) =>
            WorkServiceMethods.Read(caller, method, JsonSerializer.SerializeToElement(payload));
        var room = new { roomId = RoomId.ToString() };

        Assert.Equal(new GetPlayerQuery(caller), Read("getPlayer", new { }));
        Assert.Equal(new LoadPreferencesQuery(caller), Read("loadPreferences", new { }));
        Assert.IsType<UpdatePreferencesCommand>(Read("updatePreferences", new { patch = new { muted = true } }));
        Assert.Equal(new SubmitScoreCommand(caller, "main", -5), Read("submitScore", new { board = "main", score = -5 }));
        Assert.Equal(new GetMyScoreQuery(caller, "main"), Read("myScore", new { board = "main" }));
        Assert.Equal(new CreateRoomCommand(caller), Read("createRoom", new { }));
        Assert.Equal(new JoinRoomCommand(caller, RoomId), Read("joinRoom", room));
        Assert.Equal(new ReadRoomCommand(caller, RoomId, null), Read("readRoom", room));
        Assert.Equal(new ReadRoomCommand(caller, RoomId, 3), Read("readRoom", new { roomId = RoomId, after = 3 }));
        Assert.IsType<SendRoomMessageCommand>(Read("sendMessage",
            new { roomId = RoomId, requestId = "m1", data = new { move = 1 } }));
        Assert.Equal(new LeaveRoomCommand(caller, RoomId), Read("leaveRoom", room));
        Assert.Equal(new CreateSocketTicketCommand(caller, RoomId), Read("socketTicket", room));
        Assert.Equal(WorkPlayerIds.For(WorkId, "player"), caller.PlayerId);
    }

    [Fact]
    public async Task A_room_view_is_the_present_players_by_pseudonym_and_the_messages_after_the_cursor()
    {
        var messages = new[]
        {
            new RoomMessage(5, "p1", "a", JsonSerializer.SerializeToElement(new { move = 1 })),
            new RoomMessage(6, "p2", "b", JsonSerializer.SerializeToElement(new { move = 2 }))
        };
        var rooms = new FakeRooms
        {
            Visit = (RoomOutcome.Ok, new RoomSnapshot(RoomId, WorkId, Now.AddHours(1), 6, 5, ["ada", "grace"],
                messages))
        };
        var handler = new ReadRoomCommandHandler(rooms, new FixedClock(Now));
        var caller = new WorkServiceCaller(WorkId, "ada", false);

        var view = await handler.Handle(new ReadRoomCommand(caller, RoomId, 5), CancellationToken.None);

        Assert.Equal((6L, false), (view.Cursor, view.ResetRequired));
        Assert.Equal([WorkPlayerIds.For(WorkId, "ada"), WorkPlayerIds.For(WorkId, "grace")],
            view.Players.Select(p => p.PlayerId));
        Assert.Equal([6L], view.Messages.Select(m => m.Sequence));
        Assert.Equal((5L, WorkRooms.PresenceRenewal), (rooms.LastAfter, rooms.LastRenewAfter));
        // Behind the retained window: the work must resynchronize.
        Assert.True((await handler.Handle(new ReadRoomCommand(caller, RoomId, 2), CancellationToken.None))
            .ResetRequired);
        // Past the room's last message: refused.
        var error = await Assert.ThrowsAsync<WorkServiceException>(() =>
            handler.Handle(new ReadRoomCommand(caller, RoomId, 7), CancellationToken.None));
        Assert.Equal("invalid-cursor", error.Code);
        rooms.Visit = (RoomOutcome.NotJoined, null);
        error = await Assert.ThrowsAsync<WorkServiceException>(() =>
            handler.Handle(new ReadRoomCommand(caller, RoomId, null), CancellationToken.None));
        Assert.Equal((404, "room-not-found", "Join the room first."), (error.Status, error.Code, error.Message));
    }

    [Fact]
    public async Task A_socket_ticket_is_looked_up_by_its_hash_for_its_room_now()
    {
        var tickets = new FakeTickets();
        var token = new string('a', 64);
        tickets.Live = new SocketTicket(SecretTokens.Hash(token), WorkId, RoomId, "player", false, Now);

        var found = await new FindSocketTicketQueryHandler(tickets, new FixedClock(Now)).Handle(
            new FindSocketTicketQuery(token, WorkId, RoomId), CancellationToken.None);

        Assert.Same(tickets.Live, found);
        Assert.Equal([(SecretTokens.Hash(token), WorkId, RoomId, Now)], tickets.Lookups);
        Assert.Equal("ffe054fe7ae0cb6dc65c3af9b61d5209f439851db43d0ba5997337df154668eb", SecretTokens.Hash(token));
    }

    [Fact]
    public async Task A_ticket_opens_a_socket_once_and_only_for_a_member_of_the_room()
    {
        var tickets = new FakeTickets();
        var access = new FakeAccess();
        var rooms = new FakeRooms();
        var ticket = new SocketTicket("hash", WorkId, RoomId, "player", true, Now);
        var handler = new OpenRoomSocketCommandHandler(tickets, access, rooms, new FixedClock(Now));

        Assert.True(await handler.Handle(new OpenRoomSocketCommand(ticket), CancellationToken.None));
        Assert.Equal([("hash", Now)], tickets.Redeemed);
        Assert.Equal([new WorkServiceCaller(WorkId, "player", true)], access.Checks);
        Assert.Equal([(new WorkServiceCaller(WorkId, "player", true), RoomId)], rooms.PresenceChecks);

        // Spent already (or expired since it was found): no membership check, no socket.
        tickets.Redeem = false;
        Assert.False(await handler.Handle(new OpenRoomSocketCommand(ticket), CancellationToken.None));
        Assert.Single(rooms.PresenceChecks);

        tickets.Redeem = true;
        rooms.Present = false;
        Assert.False(await handler.Handle(new OpenRoomSocketCommand(ticket), CancellationToken.None));

        // Access gone: the services' own refusal.
        rooms.Present = true;
        access.Allowed = false;
        await Assert.ThrowsAsync<WorkServiceException>(() =>
            handler.Handle(new OpenRoomSocketCommand(ticket), CancellationToken.None));
    }

    private sealed class FakeAccess : IWorkServiceAccess
    {
        public bool Allowed { get; set; } = true;
        public List<WorkServiceCaller> Checks { get; } = [];

        public Task RequireAsync(WorkServiceCaller caller, CancellationToken ct = default)
        {
            Checks.Add(caller);
            return Allowed ? Task.CompletedTask : throw new WorkServiceException(404, "not-found", "Game unavailable.");
        }
    }

    private sealed class FakeMediator : IMediator
    {
        public object Answer { get; } = new { entries = Array.Empty<object>() };
        public List<object> Sent { get; } = [];

        public Task<object?> Send(object request, CancellationToken cancellationToken = default)
        {
            Sent.Add(request);
            return Task.FromResult<object?>(Answer);
        }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task Publish(object notification, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
            where TNotification : INotification => throw new NotSupportedException();
    }

    private sealed class FakeRooms : IWorkRoomStore
    {
        public bool Present { get; set; } = true;
        public (RoomOutcome, RoomSnapshot?) Visit { get; set; } = (RoomOutcome.NotFound, null);
        public long LastAfter { get; private set; }
        public TimeSpan LastRenewAfter { get; private set; }
        public List<(WorkServiceCaller, Guid)> PresenceChecks { get; } = [];

        public Task<RoomOutcome> CreateAsync(WorkServiceCaller creator, Guid roomId, DateTimeOffset now,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<(RoomOutcome Outcome, RoomSnapshot? Room)> JoinAsync(WorkServiceCaller caller, Guid roomId,
            DateTimeOffset now, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<(RoomOutcome Outcome, RoomSnapshot? Room)> VisitAsync(WorkServiceCaller caller, Guid roomId,
            long after, DateTimeOffset now, TimeSpan renewAfter, CancellationToken ct = default)
        {
            (LastAfter, LastRenewAfter) = (after, renewAfter);
            return Task.FromResult(Visit);
        }

        public Task<(RoomOutcome Outcome, RoomSnapshot? Room)> SendAsync(WorkServiceCaller caller, Guid roomId,
            string requestId, JsonElement data, DateTimeOffset now, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<RoomOutcome> LeaveAsync(WorkServiceCaller caller, Guid roomId, DateTimeOffset now,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> IsPresentAsync(WorkServiceCaller caller, Guid roomId, DateTimeOffset now,
            CancellationToken ct = default)
        {
            PresenceChecks.Add((caller, roomId));
            return Task.FromResult(Present);
        }

        public Task AddTicketAsync(string hash, WorkServiceCaller caller, Guid roomId, DateTimeOffset expiresAt,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeTickets : ISocketTicketStore
    {
        public SocketTicket? Live { get; set; }
        public bool Redeem { get; set; } = true;
        public List<(string, Guid, Guid, DateTimeOffset)> Lookups { get; } = [];
        public List<(string, DateTimeOffset)> Redeemed { get; } = [];

        public Task<SocketTicket?> FindAsync(string hash, Guid workId, Guid roomId, DateTimeOffset now,
            CancellationToken ct = default)
        {
            Lookups.Add((hash, workId, roomId, now));
            return Task.FromResult(Live);
        }

        public Task<bool> RedeemAsync(string hash, DateTimeOffset now, CancellationToken ct = default)
        {
            if (Redeem)
                Redeemed.Add((hash, now));
            return Task.FromResult(Redeem);
        }
    }
}
