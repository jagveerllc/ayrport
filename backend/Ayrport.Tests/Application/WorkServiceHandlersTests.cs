using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using Ayrport.Application.WorkServices;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.SignIn;
using MediatR;

namespace Ayrport.Tests.Application;

/// <summary>
/// The requests of a running work and the room socket's handshake: a request checks access, finds the version that runs, and then reads
/// what it asks into a request of its own; a ticket is found for its own room, unexpired, spent once, and opens a socket only for a
/// player who may still play and is in the room. <c>AyrMessagesTests</c> has the format's own cases.
/// </summary>
public sealed class WorkServiceHandlersTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid WorkId = Guid.NewGuid();
    private static readonly Guid RoomId = Guid.NewGuid();

    private readonly FakeAccess access = new();
    private readonly FakeStudioWorks works = new();
    private readonly FakeReleases releases = new();
    private readonly FakeSender sender = new();

    /// <summary>The active version and a newer one, each with a board and an achievement of its own.</summary>
    private readonly EditableRelease active = Version("old");
    private readonly EditableRelease newer = Version("new");

    public WorkServiceHandlersTests()
    {
        works.Add(new EditableWork("ws_studio") { Id = WorkId, ActiveReleaseId = active.Id });
        releases.Releases.AddRange([active, newer]);
    }

    private static EditableRelease Version(string id) => new(WorkId)
    {
        Contents = TestVersions.Says() with
        {
            Uses = [WorkServiceRequests.Rooms], Boards = [new(id, id, "highest", "number", 0)], Achievements = [new(id, id, id, false)]
        }
    };

    private Task<WorkServiceAnswer> CallAsync(string? service, object? with = null, Guid? release = null, bool test = false,
        TimeProvider? clock = null, CancellationToken ct = default) =>
        new CallWorkServiceCommandHandler(access, works, releases, sender, clock ?? new FixedClock(Now)).Handle(new CallWorkServiceCommand(
            "player", WorkId, release, test, service, with is null ? default : JsonSerializer.SerializeToElement(with)), ct);

    [Fact]
    public async Task Access_comes_before_anything_that_the_request_says()
    {
        access.Allowed = false;

        var answer = await CallAsync("teleport", 1);

        Assert.Equal(ServiceErrors.Unavailable, answer.Error!.Code);
        Assert.Equal([new WorkServiceCaller(WorkId, "player", false)], access.Checks);
        Assert.Empty(works.Finds);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task Accounts_out_of_reach_is_unavailable_because_nothing_was_done()
    {
        var work = new WorkSnapshot(WorkId, "ws_studio", WorkAudience.Public, true, true, false);
        var down = new WorkReadService(new FakeWorks().With(work), new FakeGrants(),
            new FakeEntitlements { Error = new AccountsUnavailableException(new HttpRequestException("Down.")) }, new FakeMemberships(),
            new FakeMakers(), new FixedClock(Now));

        var error = await Assert.ThrowsAsync<WorkServiceException>(() =>
            new WorkServiceAccess(down).RequireAsync(new WorkServiceCaller(WorkId, "player", false)));

        Assert.Equal(ServiceErrors.Unavailable, error.Code);
    }

    [Fact]
    public async Task The_boards_and_achievements_are_those_of_the_version_that_runs()
    {
        foreach (var (release, test, there, missing) in new[]
                 {
                     ((Guid?)null, false, "old", "new"), (active.Id, false, "old", "new"),
                     (newer.Id, false, "new", "old"), (newer.Id, true, "new", "old")
                 })
        {
            sender.Sent.Clear();
            var caller = new WorkServiceCaller(WorkId, "player", test);
            Assert.Null((await CallAsync("scores.submit", new { board = there, score = 5 }, release, test)).Error);
            Assert.Null((await CallAsync("achievements.unlock", new { id = there }, release, test)).Error);
            Assert.Equal([new SubmitScoreCommand(caller, new WorkBoard(there, there, "highest", "number", 0), 5),
                new UnlockAchievementCommand(caller, there)], sender.Sent);
            foreach (var (service, with) in new (string, object)[]
                     {
                         ("scores.submit", new { board = missing, score = 5 }), ("scores.mine", new { board = missing }),
                         ("scores.top", new { board = missing }), ("achievements.unlock", new { id = missing })
                     })
                Assert.Equal(ServiceErrors.NotFound, (await CallAsync(service, with, release, test)).Error!.Code);
            Assert.Equal(2, sender.Sent.Count);
        }
    }

    [Fact]
    public async Task A_version_that_isnt_there_is_unavailable()
    {
        newer.Invalidate();
        var elsewhere = new EditableRelease(Guid.NewGuid());
        releases.Releases.Add(elsewhere);
        foreach (var release in new[] { newer.Id, elsewhere.Id, Guid.NewGuid() })
            Assert.Equal(ServiceErrors.Unavailable, (await CallAsync("saves.list", release: release)).Error!.Code);
        // A maker's test is of one version, and never of whatever is active.
        Assert.Equal(ServiceErrors.Unavailable, (await CallAsync("saves.list", test: true)).Error!.Code);
        works.Works[WorkId].ActiveReleaseId = null;
        Assert.Equal(ServiceErrors.Unavailable, (await CallAsync("saves.list")).Error!.Code);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task Nobody_knows_what_happened_to_a_request_that_took_too_long()
    {
        // What the store was about to do can still have been done.
        sender.Reply = async ct => { await Task.Delay(Timeout.Infinite, ct); return null; };
        Assert.Equal(ServiceErrors.Failed, (await CallAsync("saves.list", clock: new ExpiringClock(Now))).Error!.Code);

        // Somebody who went away gets no answer, and a failure of the server is no answer of the format.
        using var gone = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CallAsync("saves.list", ct: gone.Token));
        sender.Reply = _ => throw new InvalidOperationException("The database went away.");
        await Assert.ThrowsAsync<InvalidOperationException>(() => CallAsync("saves.list"));
        sender.Reply = _ => throw new WorkServiceException(ServiceErrors.Conflict, "Changed.");
        Assert.Equal(ServiceErrors.Conflict, (await CallAsync("saves.list")).Error!.Code);
    }

    [Theory]
    [InlineData(ServiceErrors.Unsupported, 400)]
    [InlineData(ServiceErrors.Invalid, 400)]
    [InlineData(ServiceErrors.NotFound, 404)]
    [InlineData(ServiceErrors.Unavailable, 404)]
    [InlineData(ServiceErrors.Conflict, 409)]
    [InlineData(ServiceErrors.Full, 409)]
    [InlineData(ServiceErrors.TooLarge, 413)]
    [InlineData(ServiceErrors.Busy, 429)]
    [InlineData(ServiceErrors.Failed, 503)]
    public void Each_error_has_its_status(string code, int status) => Assert.Equal(status, new WorkServiceException(code, "").Status);

    [Theory]
    [InlineData("rooms.join", "{}")]
    [InlineData("rooms.join", """{"roomId":"not-a-guid"}""")]
    [InlineData("rooms.read", """{"roomId":"{room}","after":-1}""")]
    [InlineData("rooms.read", """{"roomId":"{room}","after":"1"}""")]
    [InlineData("rooms.read", """{"roomId":"{room}","after":null}""")]
    [InlineData("rooms.send", """{"roomId":"{room}","requestId":"m","data":[1]}""")]
    [InlineData("rooms.send", """{"roomId":"{room}","requestId":"m"}""")]
    [InlineData("rooms.send", """{"roomId":"{room}","data":{}}""")]
    [InlineData("rooms.send", """{"roomId":"{room}","requestId":"","data":{}}""")]
    [InlineData("rooms.send", """{"roomId":"{room}","requestId":"a\nb","data":{}}""")]
    [InlineData("rooms.send", """{"roomId":"{room}","requestId":"m","data":{"half":"\ud83c"}}""")]
    [InlineData("rooms.create", "[]")]
    [InlineData("rooms.create", "null")]
    public void A_request_for_a_room_with_a_wrong_form_is_invalid(string service, string with) =>
        Assert.Equal(ServiceErrors.Invalid, Assert.Throws<WorkServiceException>(() => Read(service, with)).Code);

    [Fact]
    public void Rooms_are_there_only_for_a_version_that_names_them()
    {
        foreach (var service in new[] { "create", "join", "read", "send", "leave", "ticket", "other" }.Select(name => "rooms." + name))
            Assert.Equal(ServiceErrors.Unsupported, Assert.Throws<WorkServiceException>(() =>
                Read(service, $$"""{"roomId":"{{RoomId}}"}""", TestVersions.Says() with { Uses = ["saves"] })).Code);
        Assert.IsType<CreateRoomCommand>(Read("rooms.create", "{}", TestVersions.Says() with { Requires = [WorkServiceRequests.Rooms] }));
    }

    [Fact]
    public void A_message_has_at_most_two_KiB_and_an_id_of_64_characters()
    {
        string Message(int bytes, int id = 64) =>
            $$$"""{"roomId":"{room}","requestId":"{{{new string('m', id)}}}","data":{"text":"{{{new string('x', bytes - 11)}}}"}}""";
        Assert.IsType<SendRoomMessageCommand>(Read("rooms.send", Message(WorkRooms.MaxMessageBytes)));
        Assert.Equal(ServiceErrors.TooLarge, Assert.Throws<WorkServiceException>(() =>
            Read("rooms.send", Message(WorkRooms.MaxMessageBytes + 1))).Code);
        Assert.Equal(ServiceErrors.Invalid, Assert.Throws<WorkServiceException>(() => Read("rooms.send", Message(20, id: 65))).Code);
    }

    [Fact]
    public void Every_request_is_read_into_its_own()
    {
        var caller = new WorkServiceCaller(WorkId, "player", false);
        var room = """{"roomId":"{room}","later":"what a request doesn't know is ignored"}""";
        Assert.Equal(new ListSavesQuery(caller), Read("saves.list", "{}"));
        Assert.Equal(new LoadSaveQuery(caller, "main"), Read("saves.load", """{"slot":"main"}"""));
        var save = Assert.IsType<SaveCommand>(Read("saves.save", """{"slot":"main","data":[1],"revision":1e3}"""));
        Assert.Equal(("main", "[1]", 1000L, "1.0.0"), (save.Slot, save.Data.GetRawText(), save.Revision, save.SavedBy));
        Assert.Equal(new DeleteSaveCommand(caller, "main", 3), Read("saves.delete", """{"slot":"main","revision":3}"""));
        Assert.Equal(new LoadSettingsQuery(caller), Read("settings.load", "{}"));
        var settings = Assert.IsType<UpdateSettingsCommand>(Read("settings.update", """{"changes":{"muted":true}}"""));
        Assert.Equal(["muted"], settings.Changes.Keys);
        Assert.Equal(-5, Assert.IsType<SubmitScoreCommand>(Read("scores.submit", """{"board":"old","score":-5}""")).Score);
        Assert.Equal("old", Assert.IsType<GetMyScoreQuery>(Read("scores.mine", """{"board":"old"}""")).Board.Id);
        Assert.Equal("old", Assert.IsType<GetTopScoresQuery>(Read("scores.top", """{"board":"old"}""")).Board.Id);
        Assert.Equal(new UnlockAchievementCommand(caller, "old"), Read("achievements.unlock", """{"id":"old"}"""));
        Assert.Equal(["old"], Assert.IsType<ListAchievementsQuery>(Read("achievements.list", "{}")).Achievements);
        Assert.Equal(new GetPersonQuery(caller), Read("person.get", "{}"));
        Assert.Equal(new CreateRoomCommand(caller), Read("rooms.create", "{}"));
        Assert.Equal(new JoinRoomCommand(caller, RoomId), Read("rooms.join", room));
        Assert.Equal(new ReadRoomCommand(caller, RoomId, null), Read("rooms.read", room));
        Assert.Equal(new ReadRoomCommand(caller, RoomId, 3), Read("rooms.read", """{"roomId":"{room}","after":3}"""));
        Assert.Equal("m1", Assert.IsType<SendRoomMessageCommand>(
            Read("rooms.send", """{"roomId":"{room}","requestId":"m1","data":{"move":1}}""")).RequestId);
        Assert.Equal(new LeaveRoomCommand(caller, RoomId), Read("rooms.leave", room));
        Assert.Equal(new CreateSocketTicketCommand(caller, RoomId), Read("rooms.ticket", room));
        Assert.Equal(WorkPlayerIds.For(WorkId, "player"), caller.PlayerId);
    }

    private IBaseRequest Read(string service, string with, WorkContents? says = null) =>
        WorkServiceRequests.Read(new WorkServiceCaller(WorkId, "player", false), says ?? active.Contents!, service,
            JsonElement.Parse(with.Replace("{room}", RoomId.ToString(), StringComparison.Ordinal)));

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
        Assert.Equal(ServiceErrors.Invalid, error.Code);
        rooms.Visit = (RoomOutcome.NotJoined, null);
        error = await Assert.ThrowsAsync<WorkServiceException>(() =>
            handler.Handle(new ReadRoomCommand(caller, RoomId, null), CancellationToken.None));
        Assert.Equal((ServiceErrors.NotFound, "Join the room first."), (error.Code, error.Message));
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
            return Allowed ? Task.CompletedTask : throw new WorkServiceException(ServiceErrors.Unavailable, "Gone.");
        }
    }

    private sealed class FakeSender : ISender
    {
        public Func<CancellationToken, Task<object?>> Reply { get; set; } = _ => Task.FromResult<object?>("done");
        public List<object> Sent { get; } = [];

        public Task<object?> Send(object request, CancellationToken cancellationToken = default)
        {
            Sent.Add(request);
            return Reply(cancellationToken);
        }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest =>
            throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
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
