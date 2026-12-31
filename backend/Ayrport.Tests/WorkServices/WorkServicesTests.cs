using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ayrport.Api.WorkServices;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using Ayrport.Application.WorkServices;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.WorkServices;

/// <summary>The services of a running title through the API and PostgreSQL: whose data it is, where it stays, and who gets none.</summary>
public sealed class WorkServicesTests
{
    private static readonly WorkBoard Points = new("points", "Points", "highest", "number", 0);
    private static readonly WorkAchievement First = new("first", "First", "Win once.", false);

    /// <summary>Bytes instead of texts, because no JSON library writes some of these.</summary>
    [PostgresFact]
    public async Task What_is_no_request_is_invalid_and_never_an_error_of_the_server()
    {
        await using var people = await TeamPeople.CreateAsync();
        var player = people.As("player");
        var work = await SeedAsync(people);
        foreach (var body in new[]
        {
            "", "no", "[]", "{}", """{"service":null}""", """{"service":"\ud83c"}""", "{\"service\":\"\u00ff\"}", "{\"\u00ff\":1}",
            """{"service":"saves.list","with":[]}""", "{\"service\":\"saves.load\",\"with\":{\"slot\":\"\u00ff\"}}",
            """{"service":"saves.load","with":{"slot":"\ud83c"}}"""
        })
        {
            // Latin-1 has ÿ as one byte that UTF-8 never has.
            using var content = new ByteArrayContent(Encoding.Latin1.GetBytes(body));
            content.Headers.ContentType = new("application/json");
            using var response = await player.PostAsync($"/api/works/{work}/services", content);
            var answer = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest && answer.Contains("\"invalid\""), $"{body}: {answer}");
        }
    }

    [PostgresFact]
    public async Task Settings_belong_to_one_person_and_title_and_change_by_name_whichever_replica_is_asked()
    {
        await using var people = await TeamPeople.CreateAsync();
        var (tab, otherTab, somebody) = (people.As("player"), people.As("player"), people.As("somebody"));
        var (work, other) = (await SeedAsync(people), await SeedAsync(people));
        async Task<string> Settings(HttpClient client, Guid title) =>
            string.Join(' ', (await client.AskAsync(title, "settings.load")).GetProperty("settings").EnumerateObject()
                .OrderBy(one => one.Name, StringComparer.Ordinal).Select(one => $"{one.Name}={one.Value}"));

        // The first ones come from two tabs at once, and none of them is lost.
        await Task.WhenAll(Enumerable.Range(0, 6).Select(i => (i % 2 == 0 ? tab : otherTab)
            .AskAsync(work, "settings.update", new { changes = new Dictionary<string, int> { ["k" + i] = i } })));
        await somebody.AskAsync(work, "settings.update", new { changes = new { k0 = 9 } });
        await tab.AskAsync(work, "settings.update", new { changes = new { k1 = (int?)null, k2 = true } });
        Assert.Equal("k0=0 k2=True k3=3 k4=4 k5=5", await Settings(otherTab, work));
        Assert.Equal("k0=9", await Settings(somebody, work));
        Assert.Equal("", await Settings(tab, other));

        // All of them together have to fit, and nothing of a change that doesn't is kept.
        await tab.AskAsync(work, "settings.update", new { changes = Enumerable.Range(6, 27).ToDictionary(i => "k" + i, i => i) });
        var full = await Settings(tab, work);
        Assert.Equal("too-large", await tab.RefusedAsync(work, "settings.update", new { changes = new { k0 = 1, k33 = 1 } }));
        Assert.Equal(full, await Settings(tab, work));
        Assert.Empty((await tab.AskAsync(work, "saves.list")).GetProperty("saves").EnumerateArray());
    }

    [PostgresFact]
    public async Task Whoever_has_no_account_keeps_nothing_here_and_a_title_that_is_gone_answers_nobody()
    {
        await using var people = await TeamPeople.CreateAsync();
        var (guest, player) = (people.Anonymous(), people.As("player"));
        var work = await SeedAsync(people);
        (string Service, object With)[] requests =
        [
            ("saves.save", new { slot = "main", data = 1, revision = (long?)null }), ("saves.load", new { slot = "main" }),
            ("settings.update", new { changes = new { loud = true } }), ("settings.load", new { }),
            ("scores.submit", new { board = "points", score = 1 }), ("scores.top", new { board = "points" }),
            ("achievements.unlock", new { id = "first" }), ("person.get", new { }), ("rooms.create", new { })
        ];
        foreach (var (service, with) in requests)
            Assert.Equal("401", await guest.RefusedAsync(work, service, with));
        await using var db = people.Db();
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(row => row.HiddenAt, DateTimeOffset.UtcNow));
        foreach (var (service, with) in requests)
            Assert.Equal("unavailable", await player.RefusedAsync(work, service, with));
        Assert.Equal((0, 0, 0, 0, 0), (await db.WorkSaves.CountAsync(), await db.WorkSettings.CountAsync(),
            await db.WorkScores.CountAsync(), await db.WorkAchievementUnlocks.CountAsync(), await db.WorkRooms.CountAsync()));
    }

    /// <summary>A maker who tries a version goes on where they play, and what others would see of it is apart.</summary>
    [PostgresFact]
    public async Task A_test_has_the_makers_own_saves_and_settings_but_scores_achievements_and_rooms_that_nobody_sees()
    {
        await using var people = await TeamPeople.CreateAsync();
        var (maker, player) = (people.As("maker"), people.As("player"));
        var work = await SeedAsync(people);
        Guid release;
        await using (var db = people.Db()) release = await db.WorkReleases.Select(row => row.Id).SingleAsync();
        Task<JsonElement> Test(string service, object? with = null) => maker.AskAsync(work, service, with, release, test: true);

        await maker.AskAsync(work, "saves.save", new { slot = "main", data = "played", revision = (long?)null });
        var save = await Test("saves.load", new { slot = "main" });
        Assert.Equal("played", save.GetProperty("data").GetString());
        await Test("saves.save", new { slot = "main", data = "tested", revision = save.GetProperty("revision").GetInt64() });
        await Test("settings.update", new { changes = new { loud = true } });
        Assert.Equal("tested", (await maker.AskAsync(work, "saves.load", new { slot = "main" })).GetProperty("data").GetString());
        Assert.True((await maker.AskAsync(work, "settings.load")).GetProperty("settings").GetProperty("loud").GetBoolean());

        await Test("scores.submit", new { board = "points", score = 999 });
        await Test("achievements.unlock", new { id = "first" });
        var room = new { roomId = (await Test("rooms.create")).GetProperty("roomId").GetGuid() };
        await player.AskAsync(work, "scores.submit", new { board = "points", score = 5 });
        foreach (var client in new[] { maker, player })
        {
            var top = (await client.AskAsync(work, "scores.top", new { board = "points" })).GetProperty("entries");
            Assert.Equal(5, Assert.Single(top.EnumerateArray()).GetProperty("score").GetInt64());
            Assert.Equal(["first: False"], Achievements(await client.AskAsync(work, "achievements.list")));
            Assert.Equal("not-found", await client.RefusedAsync(work, "rooms.join", room));
        }
        Assert.Equal(999, (await Test("scores.mine", new { board = "points" })).GetProperty("best").GetInt64());
        Assert.Equal(["first: True"], Achievements(await Test("achievements.list")));

        // Only who may edit the title can test it.
        Assert.Equal("unavailable", await player.RefusedAsync(work, "scores.top", new { board = "points" }, release, test: true));
    }

    [PostgresFact]
    public async Task What_a_player_reached_stays_when_another_version_becomes_the_active_one()
    {
        await using var people = await TeamPeople.CreateAsync();
        var (maker, player) = (people.As("maker"), people.As("player"));
        var work = await SeedAsync(people);
        var next = TestVersions.Release(work, TestVersions.Says(version: "2.0.0") with { Boards = [Points] });
        next.InactiveSince = next.CreatedAt;
        Guid first;
        string workspace;
        await using (var db = people.Db())
        {
            first = await db.WorkReleases.Select(row => row.Id).SingleAsync();
            workspace = await db.Works.Select(row => row.WorkspaceId).SingleAsync();
            db.WorkReleases.Add(next);
            db.ReleaseFiles.Add(TestVersions.File(next.Id));
            await db.SaveChangesAsync();
        }
        async Task Activate(Guid release) => Assert.Equal(HttpStatusCode.OK, (await maker.PutAsJsonAsync(
            $"/api/workspaces/{workspace}/works/{work}/active-release", new { releaseId = release })).StatusCode);
        async Task<(string? Data, string? SavedBy)> Save()
        {
            var save = await player.AskAsync(work, "saves.load", new { slot = "main" });
            return (save.GetProperty("data").GetString(), save.GetProperty("savedBy").GetString());
        }
        var saved = await player.AskAsync(work, "saves.save", new { slot = "main", data = "one", revision = (long?)null });
        await player.AskAsync(work, "settings.update", new { changes = new { loud = true } });
        await player.AskAsync(work, "scores.submit", new { board = "points", score = 5 });
        await player.AskAsync(work, "achievements.unlock", new { id = "first" });

        // Nobody but its maker gets anything from a version before it is out.
        Assert.Equal("unavailable", await player.RefusedAsync(work, "scores.top", new { board = "points" }, next.Id));
        await Activate(next.Id);
        await player.AskAsync(work, "scores.top", new { board = "points" }, next.Id);

        Assert.Equal(("one", "1.0.0"), await Save());
        Assert.True((await player.AskAsync(work, "settings.load")).GetProperty("settings").GetProperty("loud").GetBoolean());
        Assert.Equal(5, (await player.AskAsync(work, "scores.mine", new { board = "points" })).GetProperty("best").GetInt64());
        await player.AskAsync(work, "saves.save", new { slot = "main", data = "two", revision = saved.GetProperty("revision").GetInt64() });
        Assert.Equal(("two", "2.0.0"), await Save());
        // This version has no achievements. Whoever still runs the earlier one has them, and they are there when it is back.
        Assert.Equal("not-found", await player.RefusedAsync(work, "achievements.unlock", new { id = "first" }));
        Assert.Empty(Achievements(await player.AskAsync(work, "achievements.list")));
        Assert.Equal(["first: True"], Achievements(await player.AskAsync(work, "achievements.list", release: first)));
        await Activate(first);
        Assert.Equal(["first: True"], Achievements(await player.AskAsync(work, "achievements.list")));
        Assert.Equal(("two", "2.0.0"), await Save());
    }

    [PostgresFact]
    public async Task A_room_is_for_those_who_joined_and_keeps_each_message_once()
    {
        await using var people = await TeamPeople.CreateAsync();
        var (first, second) = (people.As("player-one"), people.As("player-two"));
        var work = await SeedAsync(people);
        var created = await first.AskAsync(work, "rooms.create");
        Assert.DoesNotContain("player-one", created.GetRawText());
        var roomId = created.GetProperty("roomId").GetGuid();
        Task<JsonElement> Send(string requestId, object data) => second.AskAsync(work, "rooms.send", new { roomId, requestId, data });

        Assert.Equal("not-found", await second.RefusedAsync(work, "rooms.read", new { roomId }));
        await second.AskAsync(work, "rooms.join", new { roomId });
        await Send("move-1", new { move = 1 });
        await Send("move-1", new { move = 1 });
        var message = Assert.Single((await first.AskAsync(work, "rooms.read", new { roomId, after = 0 })).GetProperty("messages")
            .EnumerateArray());
        Assert.Equal(WorkPlayerIds.For(work, "player-two"), message.GetProperty("playerId").GetString());
        Assert.Equal("conflict", await second.RefusedAsync(work, "rooms.send",
            new { roomId, requestId = "move-1", data = new { move = 2 } }));
        Assert.Equal("too-large", await second.RefusedAsync(work, "rooms.send",
            new { roomId, requestId = "big", data = new { text = new string('x', WorkRooms.MaxMessageBytes) } }));

        // Only the last ones are kept, and whoever read before them hears that they missed some.
        for (var i = 2; i <= WorkRooms.RetainedMessages + 2; i++) await Send("move-" + i, new { move = i });
        var late = await first.AskAsync(work, "rooms.read", new { roomId, after = 0 });
        Assert.Equal(WorkRooms.RetainedMessages, late.GetProperty("messages").GetArrayLength());
        Assert.True(late.GetProperty("resetRequired").GetBoolean());

        await second.AskAsync(work, "rooms.leave", new { roomId });
        Assert.Equal("not-found", await second.RefusedAsync(work, "rooms.send",
            new { roomId, requestId = "left", data = new { move = 1 } }));
        await using var db = people.Db();
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(row => row.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Equal("unavailable", await first.RefusedAsync(work, "rooms.read", new { roomId }));
    }

    [PostgresFact]
    public async Task Live_events_reach_every_replica_and_a_ticket_opens_one_socket()
    {
        await using var people = await LiveRooms.StartAsync();
        var work = await LiveRooms.SeedAsync(people);
        var (firstHost, secondHost) = (people.Host("player-one"), people.Host("player-two"));
        var (first, second) = (firstHost.CreateClient(), secondHost.CreateClient());
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var room = (await first.AskAsync(work, "rooms.create")).GetProperty("roomId").GetGuid();
        await second.AskAsync(work, "rooms.join", new { roomId = room });
        var ticket = await first.TicketAsync(work, room);
        using var one = await firstHost.OpenAsync(work, room, ticket, deadline.Token);
        using var two = await secondHost.OpenAsync(work, room, await second.TicketAsync(work, room), deadline.Token);
        foreach (var socket in new[] { one, two }) Assert.Contains("connected", await socket.HearAsync(deadline.Token));

        await one.SayAsync("""{"type":"event","data":{"x":42}}""", deadline.Token);
        var heard = await two.HearJsonAsync(deadline.Token);
        Assert.Equal(42, heard.GetProperty("data").GetProperty("x").GetInt32());
        Assert.Equal(WorkPlayerIds.For(work, "player-one"), heard.GetProperty("playerId").GetString());

        using var replay = await secondHost.OpenAsync(work, room, ticket, deadline.Token);
        await Assert.ThrowsAnyAsync<Exception>(() => replay.HearAsync(deadline.Token));

        // A text with half of a character is no message of the format, and ends only the socket that sent it.
        await two.SayAsync("""{"type":"event","data":{"text":"\ud83c"}}""", deadline.Token);
        await Assert.ThrowsAnyAsync<Exception>(() => two.HearAsync(deadline.Token));
        await one.SayAsync("""{"type":"event","data":{"x":43}}""", deadline.Token);
        foreach (var x in new[] { 42, 43 })
            Assert.Equal(x, (await one.HearJsonAsync(deadline.Token)).GetProperty("data").GetProperty("x").GetInt32());
        Assert.False(deadline.IsCancellationRequested);
    }

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Database_failure_after_upgrade_aborts_the_socket_without_escaping(bool failOnRedemption)
    {
        var tickets = new FailingTickets(failOnRedemption);
        var probe = new RequestProbe();
        await using var people = await LiveRooms.StartAsync(services =>
            services.AddSingleton<ISocketTicketStore>(tickets).AddSingleton<IStartupFilter>(probe));
        var work = await LiveRooms.SeedAsync(people);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var socket = await people.Host("player-one").OpenAsync(work, Guid.NewGuid(), new string('a', 43), deadline.Token);
        // Both an abort and an uncaught exception disconnect the peer. Check the server pipeline too.
        await probe.Completed.Task.WaitAsync(deadline.Token);
        Assert.Equal(1, tickets.Lookups);
        Assert.Equal(failOnRedemption ? 1 : 0, tickets.Redemptions);
        await Assert.ThrowsAnyAsync<Exception>(() => socket.HearAsync(deadline.Token));
        Assert.False(deadline.IsCancellationRequested);
    }

    private sealed class RequestProbe : IStartupFilter
    {
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, run) =>
            {
                try { await run(context); Completed.TrySetResult(); }
                catch (Exception error) { Completed.TrySetException(error); throw; }
            });
            next(app);
        };
    }

    private sealed class FailingTickets(bool failOnRedemption) : ISocketTicketStore
    {
        public int Lookups { get; private set; }
        public int Redemptions { get; private set; }

        public Task<SocketTicket?> FindAsync(string hash, Guid workId, Guid roomId, DateTimeOffset now,
            CancellationToken ct = default)
        {
            Lookups++;
            if (!failOnRedemption) throw new Npgsql.NpgsqlException("Unavailable");
            return Task.FromResult<SocketTicket?>(new(hash, workId, roomId, "player-one", false, now));
        }

        public Task<bool> RedeemAsync(string hash, DateTimeOffset now, CancellationToken ct = default)
        {
            Redemptions++;
            throw new Npgsql.NpgsqlException("Unavailable");
        }
    }

    /// <summary>Each achievement of the version, and whether the player has it.</summary>
    private static IEnumerable<string> Achievements(JsonElement list) => list.GetProperty("achievements").EnumerateArray()
        .Select(one => $"{one.GetProperty("id")}: {one.GetProperty("unlockedAt").ValueKind != JsonValueKind.Null}");

    /// <summary>A public title of a team, "maker" its owner, with a board, an achievement and rooms.</summary>
    private static async Task<Guid> SeedAsync(TeamPeople people)
    {
        var team = people.Accounts.Team("makers", "maker");
        people.Accounts.Publish(team);
        await using var db = people.Db();
        return await PlayableWorks.SeedAsync(db, team, WorkAudience.Public, change: says => says with
        {
            Boards = [Points], Achievements = [First], Uses = [WorkServiceRequests.Rooms]
        });
    }
}
