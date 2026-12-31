using System.Text.Json;
using Ayrport.Application.WorkServices;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ayrport.Tests.WorkServices;

/// <summary>
/// The work services' stores against PostgreSQL: polling a room reads without writing (presence is renewed at most
/// every <see cref="WorkRooms.PresenceRenewal"/>), rooms keep their last messages as rows, and a score on an existing
/// board never waits for the work's board lock.
/// </summary>
public sealed class WorkServiceStorePostgresTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task Polling_a_room_renews_presence_at_most_every_ten_seconds_and_quiet_players_leave()
    {
        var server = PostgresFactAttribute.ServerConnectionString;
        await using var database = await TemporaryDatabase.CreateAsync(server);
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
        // Another partition never sees the room.
        Assert.Equal(RoomOutcome.NotFound,
            (await store.JoinAsync(grace with { Preview = true }, room, later)).Outcome);
    }

    [PostgresFact]
    public async Task A_room_closes_an_hour_after_a_player_was_last_there_and_only_open_rooms_count()
    {
        var server = PostgresFactAttribute.ServerConnectionString;
        await using var database = await TemporaryDatabase.CreateAsync(server);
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
        var server = PostgresFactAttribute.ServerConnectionString;
        await using var database = await TemporaryDatabase.CreateAsync(server);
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
    public async Task A_score_on_an_existing_board_never_waits_for_the_board_lock_and_boards_are_limited()
    {
        var server = PostgresFactAttribute.ServerConnectionString;
        await using var database = await TemporaryDatabase.CreateAsync(server);
        await using var db = await OpenAsync(database);
        var work = await SeedWorkAsync(db);
        var store = new WorkScoreStore(db, new PlayerNameStore(db, db.People()));
        var ada = new WorkServiceCaller(work, "ada", false);
        var editor = new WorkServiceCaller(work, "editor", Preview: true);

        // Players can't put a board on the work's page. A preview by its editors makes the boards that the work uses.
        Assert.Equal(ScoreSubmission.UnknownBoard, (await store.SubmitAsync(ada, "main", 10, T0)).Outcome);
        Assert.Equal(0, await db.WorkBoards.CountAsync(b => b.WorkId == work));
        Assert.Equal(ScoreSubmission.Kept, (await store.SubmitAsync(editor, "main", 1, T0)).Outcome);

        Assert.Equal(ScoreSubmission.Kept, (await store.SubmitAsync(ada, "main", 10, T0)).Outcome);
        Assert.Equal(10, (await store.SubmitAsync(ada, "main", 5, T0.AddSeconds(1))).Best!.Score);
        var best = (await store.SubmitAsync(ada, "main", 12, T0.AddSeconds(2))).Best!;
        Assert.Equal((12L, T0.AddSeconds(2)), (best.Score, best.UpdatedAt));

        // Another request holds the work's board lock (it is making a board).
        await using var other = new NpgsqlConnection(database.ConnectionString);
        await other.OpenAsync();
        await using var holding = await other.BeginTransactionAsync();
        await using (var take = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", other, holding))
        {
            take.Parameters.AddWithValue("key", $"boards:{work}");
            await take.ExecuteNonQueryAsync();
        }
        var grace = new WorkServiceCaller(work, "grace", false);
        using (var quick = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            Assert.Equal(ScoreSubmission.Kept, (await store.SubmitAsync(grace, "main", 3, T0, quick.Token)).Outcome);
        // A new board waits for it.
        var making = store.SubmitAsync(editor, "second", 1, T0);
        await Task.Delay(500);
        Assert.False(making.IsCompleted);
        await holding.RollbackAsync();
        Assert.Equal(ScoreSubmission.Kept, (await making).Outcome);

        await using var fresh = await OpenAsync(database);
        var counted = new WorkScoreStore(fresh, new PlayerNameStore(fresh, fresh.People()));
        for (var n = 2; n < WorkScores.MaxBoards; n++)
            Assert.Equal(ScoreSubmission.Kept, (await counted.SubmitAsync(editor, $"b{n}", n, T0)).Outcome);
        Assert.Equal(ScoreSubmission.BoardLimit, (await counted.SubmitAsync(editor, "one-too-many", 1, T0)).Outcome);
        Assert.Equal(ScoreSubmission.Kept, (await counted.SubmitAsync(ada with { Preview = true }, "main", 1, T0))
            .Outcome);
        Assert.Equal(["ada", "grace"], (await counted.TopAsync(work, false, "main", BoardSettings.Default, 50, "ada"))
            .Select(s => s.PlayerId).Select(id => id == ada.PlayerId ? "ada" : "grace"));
        Assert.Equal(WorkScores.MaxBoards, await fresh.WorkBoards.CountAsync(b => b.WorkId == work));
    }

    [PostgresFact]
    public async Task An_ascending_board_keeps_the_lowest_score_and_ranks_lowest_first()
    {
        var server = PostgresFactAttribute.ServerConnectionString;
        await using var database = await TemporaryDatabase.CreateAsync(server);
        await using var db = await OpenAsync(database);
        var work = await SeedWorkAsync(db);
        var lap = new BoardSettings("Fastest lap", BoardOrders.Ascending, BoardFormats.Time, 0);
        Assert.Equal(BoardSave.Saved, await new WorkBoardStore(db, new PlayerNameStore(db, db.People())).SaveAsync(work, "lap", lap, T0));
        var store = new WorkScoreStore(db, new PlayerNameStore(db, db.People()));
        var ada = new WorkServiceCaller(work, "ada", false);
        var grace = new WorkServiceCaller(work, "grace", false);
        var alan = new WorkServiceCaller(work, "alan", false);

        var first = (await store.SubmitAsync(ada, "lap", 61_000, T0)).Best!;
        Assert.Equal((61_000L, true), (first.Score, first.Improved));
        var slower = (await store.SubmitAsync(ada, "lap", 65_000, T0.AddSeconds(1))).Best!;
        Assert.Equal((61_000L, false, T0), (slower.Score, slower.Improved, slower.UpdatedAt));
        var faster = (await store.SubmitAsync(ada, "lap", 59_500, T0.AddSeconds(2))).Best!;
        Assert.Equal((59_500L, true), (faster.Score, faster.Improved));
        await store.SubmitAsync(grace, "lap", 58_000, T0);
        await store.SubmitAsync(alan, "lap", 59_500, T0.AddSeconds(3));

        Assert.Equal(lap, await store.FindBoardAsync(work, "lap"));
        var top = await store.TopAsync(work, false, "lap", lap, 50, "ada");
        Assert.Equal([58_000L, 59_500L, 59_500L], top.Select(s => s.Score));
        Assert.Equal([1, 2, 2], WorkScores.Rank(top).Select(s => s.Rank));
        Assert.Equal(2, (await store.FindAsync(work, false, "lap", lap, "alan"))!.Rank);
        Assert.Null(await store.FindAsync(work, true, "lap", lap, "alan"));

        // The work page's totals use the board's order too.
        var listed = Assert.Single(await new WorkBoardStore(db, new PlayerNameStore(db, db.People())).ListAsync(work, "ada"));
        Assert.Equal((3, 58_000L, 59_500L, 2), (listed.Players, listed.TopScore, listed.MyScore, listed.MyRank));
        Assert.Equal(lap, listed.Board.Settings);

        // Deleting the board deletes its scores. Players' works don't bring it back; a preview does, with the default settings.
        Assert.True(await new WorkBoardStore(db, new PlayerNameStore(db, db.People())).DeleteAsync(work, "lap", T0));
        Assert.False(await new WorkBoardStore(db, new PlayerNameStore(db, db.People())).DeleteAsync(work, "lap", T0));
        Assert.Equal(0, await db.WorkScores.CountAsync(s => s.WorkId == work));
        Assert.Equal(ScoreSubmission.UnknownBoard, (await store.SubmitAsync(ada, "lap", 70_000, T0)).Outcome);
        await store.SubmitAsync(ada with { Preview = true }, "lap", 70_000, T0);
        Assert.Equal(BoardSettings.Default, await store.FindBoardAsync(work, "lap"));
        var studio = Assert.Single(await new WorkBoardStore(db, new PlayerNameStore(db, db.People())).ListStudioAsync(work));
        Assert.Equal((0, 1), (studio.Players, studio.PreviewPlayers));
    }

    private static async Task<AyrportDbContext> OpenAsync(TemporaryDatabase database)
    {
        var db = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options);
        await db.Database.MigrateAsync();
        return db;
    }

    private static async Task<Guid> SeedWorkAsync(AyrportDbContext db)
    {
        var work = db.Works.Add(new WorkRecord
        {
            Id = Guid.NewGuid(), WorkspaceId = "ws_team", Slug = "game-" + Guid.NewGuid().ToString("N"), Title = "Game",
            Description = "", Audience = WorkAudience.Public, CreatedAt = T0, UpdatedAt = T0
        }).Entity;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return work.Id;
    }
}
