using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Application.WorkServices;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.WorkServices;

/// <summary>
/// The stores of rooms and scores against PostgreSQL: polling a room reads without writing (presence is renewed at most
/// every <see cref="WorkRooms.PresenceRenewal"/>), rooms keep their last messages as rows, and the best score stays.
/// </summary>
public sealed class WorkServiceStorePostgresTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task Polling_a_room_renews_presence_at_most_every_ten_seconds_and_quiet_players_leave()
    {
        await using var database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        await using var db = await OpenAsync(database);
        var work = await SeedWorkAsync(db);
        var store = new WorkRoomStore(db);
        var ada = new WorkServiceCaller(work, "ada", false);
        var grace = new WorkServiceCaller(work, "grace", false);
        var room = Guid.NewGuid();

        Assert.Equal(RoomOutcome.Ok, await store.CreateAsync(ada, room, T0));
        Assert.Equal(RoomOutcome.Ok, (await store.JoinAsync(grace, room, T0.AddSeconds(1))).Outcome);
        async Task<DateTimeOffset> SeenAt(string subject) =>
            (await db.WorkRoomPlayers.AsNoTracking().SingleAsync(p => p.RoomId == room && p.Subject == subject))
            .SeenAt;

        // Within the renewal window a read writes nothing.
        var (outcome, snapshot) = await store.VisitAsync(ada, room, 0, T0.AddSeconds(9), WorkRooms.PresenceRenewal);
        Assert.Equal(RoomOutcome.Ok, outcome);
        Assert.Equal(["ada", "grace"], snapshot!.Subjects);
        Assert.Equal(T0, await SeenAt("ada"));
        // After it, the read renews (and ada becomes the most recently active).
        (_, snapshot) = await store.VisitAsync(ada, room, 0, T0.AddSeconds(10), WorkRooms.PresenceRenewal);
        Assert.Equal(T0.AddSeconds(10), await SeenAt("ada"));
        Assert.Equal(["grace", "ada"], snapshot!.Subjects);

        // A minute without activity: grace is no longer present or listed.
        var later = T0.AddSeconds(62);
        (_, snapshot) = await store.VisitAsync(ada, room, 0, later, WorkRooms.PresenceRenewal);
        Assert.Equal(["ada"], snapshot!.Subjects);
        Assert.False(await store.IsPresentAsync(grace, room, later));
        Assert.True(await store.IsPresentAsync(ada, room, later));
        // She never left, so her next read brings her back. After leaving, only joining does.
        (outcome, snapshot) = await store.VisitAsync(grace, room, 0, later, WorkRooms.PresenceRenewal);
        Assert.Equal(RoomOutcome.Ok, outcome);
        Assert.Equal(["ada", "grace"], snapshot!.Subjects);
        Assert.Equal(RoomOutcome.Ok, await store.LeaveAsync(grace, room, later));
        Assert.Equal(RoomOutcome.NotJoined, await store.LeaveAsync(grace, room, later));
        Assert.Equal(RoomOutcome.NotJoined,
            (await store.VisitAsync(grace, room, 0, later, WorkRooms.PresenceRenewal)).Outcome);
        // A test never sees the room of players.
        Assert.Equal(RoomOutcome.NotFound,
            (await store.JoinAsync(grace with { Test = true }, room, later)).Outcome);
    }

    [PostgresFact]
    public async Task A_room_closes_an_hour_after_a_player_was_last_there_and_only_open_rooms_count()
    {
        await using var database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        await using var db = await OpenAsync(database);
        var work = await SeedWorkAsync(db);
        var store = new WorkRoomStore(db);
        var ada = new WorkServiceCaller(work, "ada", false);
        var room = Guid.NewGuid();
        Assert.Equal(RoomOutcome.Ok, await store.CreateAsync(ada, room, T0));
        async Task<DateTimeOffset> OpenUntil(DateTimeOffset now) =>
            (await store.VisitAsync(ada, room, 0, now, WorkRooms.PresenceRenewal)).Room!.ExpiresAt;

        // Reads in the first ten minutes leave the room's row alone; a later one gives it a whole hour again.
        Assert.Equal(T0.AddHours(1), await OpenUntil(T0.AddMinutes(9)));
        Assert.Equal(T0.AddHours(1.5), await OpenUntil(T0.AddMinutes(30)));
        // A match can go on for as long as somebody plays it, and a player can come back within the hour.
        for (var minutes = 80; minutes <= 300; minutes += 55)
            Assert.Equal(T0.AddMinutes(minutes + 60), await OpenUntil(T0.AddMinutes(minutes)));

        var last = T0.AddMinutes(300);
        for (var n = 1; n < WorkRooms.MaxRoomsPerCreator; n++)
            Assert.Equal(RoomOutcome.Ok, await store.CreateAsync(ada, Guid.NewGuid(), last));
        Assert.Equal(RoomOutcome.CreatorLimit, await store.CreateAsync(ada, Guid.NewGuid(), last));
        for (var n = WorkRooms.MaxRoomsPerCreator; n < WorkRooms.MaxLiveRooms; n++)
            Assert.Equal(RoomOutcome.Ok, await store.CreateAsync(ada with { Subject = $"p{n}" }, Guid.NewGuid(), last));
        var late = ada with { Subject = "late" };
        Assert.Equal(RoomOutcome.WorkLimit, await store.CreateAsync(late, Guid.NewGuid(), last));
        Assert.Equal(RoomOutcome.NotFound, (await store.JoinAsync(ada, room, last.AddHours(1))).Outcome);
        Assert.Equal(RoomOutcome.Ok, await store.CreateAsync(late, Guid.NewGuid(), last.AddHours(1)));
    }

    [PostgresFact]
    public async Task A_room_holds_eight_present_players_and_keeps_its_last_64_messages_as_rows()
    {
        await using var database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        await using var db = await OpenAsync(database);
        var work = await SeedWorkAsync(db);
        var store = new WorkRoomStore(db);
        var host = new WorkServiceCaller(work, "host", false);
        var room = Guid.NewGuid();
        Assert.Equal(RoomOutcome.Ok, await store.CreateAsync(host, room, T0));
        for (var n = 1; n < WorkRooms.MaxPlayers; n++)
            Assert.Equal(RoomOutcome.Ok,
                (await store.JoinAsync(new WorkServiceCaller(work, $"p{n}", false), room, T0)).Outcome);
        var ninth = new WorkServiceCaller(work, "ninth", false);
        Assert.Equal(RoomOutcome.Full, (await store.JoinAsync(ninth, room, T0.AddSeconds(30))).Outcome);
        // Once one of them goes quiet there is space, and who takes it first has it.
        var quiet = new WorkServiceCaller(work, "p1", false);
        for (var n = 2; n < WorkRooms.MaxPlayers; n++)
            await store.VisitAsync(quiet with { Subject = $"p{n}" }, room, 0, T0.AddSeconds(50), TimeSpan.Zero);
        await store.VisitAsync(host, room, 0, T0.AddSeconds(50), TimeSpan.Zero);
        Assert.Equal(RoomOutcome.Ok, (await store.JoinAsync(ninth, room, T0.AddSeconds(61))).Outcome);
        Assert.Equal(RoomOutcome.Full,
            (await store.VisitAsync(quiet, room, 0, T0.AddSeconds(61), WorkRooms.PresenceRenewal)).Outcome);
        Assert.Equal(RoomOutcome.Ok, await store.LeaveAsync(ninth, room, T0.AddSeconds(61)));

        var now = T0.AddSeconds(62);
        JsonElement Data(int n) => JsonSerializer.SerializeToElement(new { move = n });
        for (var n = 1; n <= WorkRooms.RetainedMessages + 6; n++)
            Assert.Equal(RoomOutcome.Ok, (await store.SendAsync(host, room, $"m{n}", Data(n), now)).Outcome);
        var (_, snapshot) = await store.VisitAsync(host, room, 0, now, WorkRooms.PresenceRenewal);
        Assert.Equal((70L, 7L), (snapshot!.Sequence, snapshot.FirstRetained));
        Assert.Equal(WorkRooms.RetainedMessages, snapshot.Messages.Count);
        Assert.Equal(WorkRooms.RetainedMessages, await db.WorkRoomMessages.CountAsync(m => m.RoomId == room));
        Assert.True(RoomView.Of(snapshot, 3).ResetRequired);
        Assert.False(RoomView.Of(snapshot, 6).ResetRequired);
        Assert.Equal([69L, 70L], (await store.VisitAsync(host, room, 68, now, WorkRooms.PresenceRenewal)).Room!
            .Messages.Select(m => m.Sequence));

        // A retry within the window is the same message; the same id with other data is refused.
        Assert.Equal(70L, (await store.SendAsync(host, room, "m70", Data(70), now)).Room!.Sequence);
        Assert.Equal(RoomOutcome.RequestKeyReused, (await store.SendAsync(host, room, "m70", Data(1), now)).Outcome);
        Assert.Equal(RoomOutcome.NotJoined, (await store.SendAsync(ninth, room, "x", Data(1), now)).Outcome);
        Assert.Equal(71L, (await store.SendAsync(quiet, room, "x", Data(1), now)).Room!.Sequence);
    }

    [PostgresFact]
    public async Task The_best_score_stays_in_the_order_of_its_board()
    {
        await using var database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        await using var db = await OpenAsync(database);
        var work = await SeedWorkAsync(db);
        var store = Scores(db);
        var lap = new WorkBoard("lap", "Fastest lap", "lowest", "time", 0);
        var coins = new WorkBoard("coins", "Coins", "highest", "number", 0);
        var ada = new WorkServiceCaller(work, "ada", false);

        Assert.Equal(new MyScore(null, null), await store.FindAsync(ada, lap));
        foreach (var (score, best, improved) in new[]
                 {
                     (61_000, 61_000, true), (65_000, 61_000, false), (61_000, 61_000, false), (59_500, 59_500, true)
                 })
            Assert.Equal(new SubmittedScore(best, improved), await store.SubmitAsync(ada, lap, score, T0));

        // Equal scores share a rank, the next one counts all before it, and who reached one first comes first.
        foreach (var (name, score, after) in new[] { ("grace", 58_000, 3), ("alan", 59_500, 2), ("mary", 60_000, 1) })
            await store.SubmitAsync(ada with { Subject = name }, lap, score, T0.AddSeconds(after));
        Assert.Equal([new(null, 58_000, 1, false), new(null, 59_500, 2, true), new(null, 59_500, 2, false), new(null, 60_000, 4, false)],
            await store.TopAsync(ada, lap));
        Assert.Equal(new MyScore(60_000, 4), await store.FindAsync(ada with { Subject = "mary" }, lap));

        // Those of tests are apart, also for the same person.
        var tester = ada with { Test = true };
        Assert.Equal(new MyScore(null, null), await store.FindAsync(tester, lap));
        Assert.Equal(new SubmittedScore(1, true), await store.SubmitAsync(tester, lap, 1, T0));
        Assert.Equal([new TopScore(null, 1, 1, true)], await store.TopAsync(tester, lap));
        Assert.Equal(new MyScore(59_500, 2), await store.FindAsync(ada, lap));

        // Of many at the same moment, the best one stays.
        await Task.WhenAll(Enumerable.Range(1, 8).Select(async score =>
        {
            await using var other = await OpenAsync(database, migrate: false);
            await Scores(other).SubmitAsync(ada, coins, score, T0);
        }));
        Assert.Equal(new MyScore(8, 1), await store.FindAsync(ada, coins));
        for (var n = 0; n < WorkScores.TopSize; n++) await store.SubmitAsync(ada with { Subject = $"p{n}" }, coins, 100 + n, T0);
        var top = await store.TopAsync(ada, coins);
        Assert.Equal((WorkScores.TopSize, 149L, 100L), (top.Count, top[0].Score, top[^1].Score));
        Assert.Equal(new MyScore(8, 51), await store.FindAsync(ada, coins));

        // A board that begins again takes nothing from another one.
        await store.ClearAsync(work, "lap");
        Assert.Equal(["coins"], (await store.CountAsync(work)).Keys);
    }

    private static WorkScoreStore Scores(AyrportDbContext db) => new(db, new WorkNameStore(db, db.People()));

    private static async Task<AyrportDbContext> OpenAsync(TemporaryDatabase database, bool migrate = true)
    {
        var db = TeamPeople.Open(database.ConnectionString);
        if (migrate) await db.Database.MigrateAsync();
        return db;
    }

    private static async Task<Guid> SeedWorkAsync(AyrportDbContext db)
    {
        var work = TestVersions.Work("ws_team");
        db.Works.Add(work);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return work.Id;
    }
}
