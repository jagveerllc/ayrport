using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Players;
using Ayrport.Application.WorkServices;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using static Ayrport.Tests.TestSupport.TeamPeople;

namespace Ayrport.Tests.Access;

/// <summary>
/// A player's own data, against PostgreSQL: their saves across works, exported and deleted per work or
/// all at once whatever happened to the works; and deleting everything Ayrport keeps about them, which ends their
/// access at once, leaves their workspaces and works to Accounts, and does nothing more when repeated.
/// </summary>
public sealed class PlayerDataPostgresTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static WorkSaveRecord Save(Guid work, string subject, string slot, string data = "{\"level\":1}") => new()
    {
        WorkId = work, Subject = subject, Slot = slot, DataJson = data, Revision = 1, SavedBy = "1.0.0", UpdatedAt = Now
    };

    private static Task<HttpResponseMessage> DeleteMyDataAsync(HttpClient client, string? confirm) =>
        client.PostAsJsonAsync("/api/me/data/delete", new { confirm });

    [PostgresFact]
    public async Task Of_two_devices_that_save_at_once_one_has_to_load_the_others_save_first()
    {
        await using var people = await TeamPeople.CreateAsync();
        var work = await SeedAsync(people);
        var devices = new[] { people.As("player-1"), people.As("player-1") };
        async Task<string> SaveAsync(int device, object data, long? revision, string slot = "main")
        {
            var (result, error) = await devices[device % 2].RequestAsync(work,
                JsonSerializer.Serialize(new { service = "saves.save", with = new { slot, data, revision } }));
            return error ?? result!.Value.GetProperty("revision").GetRawText();
        }

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => SaveAsync(i, new { from = i }, null)));
        Assert.Equal(5, answers.Count(answer => answer == "conflict"));
        var first = long.Parse(answers.Single(answer => answer != "conflict"));
        // The same save again, from wherever, is done already.
        answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => SaveAsync(i, new { level = 2 }, first)));
        var second = long.Parse(Assert.Single(answers.Distinct()));
        Assert.True(second > first);

        // A number never comes again, so nobody takes a new save for the one that they deleted.
        await devices[0].AskAsync(work, "saves.delete", new { slot = "main", revision = second });
        Assert.Equal("conflict", await SaveAsync(1, new { level = 3 }, second));
        Assert.True(long.Parse(await SaveAsync(1, new { level = 3 }, null)) > second);

        // With every slot in use, one that exists still says that it changed: what is new there can be merged, and a full title can't.
        for (var i = 1; i < WorkSaves.MaxSlots; i++) await SaveAsync(0, i, null, $"s{i}");
        Assert.Equal("conflict", await SaveAsync(0, 0, null, "s1"));
        Assert.Equal("full", await SaveAsync(0, 0, null, "other"));
        await using var db = people.Db();
        Assert.Equal(WorkSaves.MaxSlots, await db.WorkSaves.CountAsync());
    }

    /// <summary>One account can't fill the database with ten full slots of every title there is.</summary>
    [PostgresFact]
    public async Task What_a_player_saves_in_all_titles_together_has_a_limit()
    {
        await using var people = await TeamPeople.CreateAsync();
        var (work, other) = (await SeedAsync(people), await SeedAsync(people));
        var (player, somebody) = (people.As("player-1"), people.As("player-2"));
        await using (var db = people.Db())
        {
            // Without compression, so that a text takes the room of its letters.
            await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "WorkSaves" ALTER COLUMN "DataJson" SET STORAGE EXTERNAL""");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "WorkSaves" ("WorkId", "Subject", "Slot", "DataJson", "Revision", "SavedBy", "UpdatedAt")
                VALUES ({other}, 'player-1', 'full', '"' || repeat('a', {WorkSaves.MaxPlayerBytes - 1000}) || '"', 1, '1.0.0', now())
                """);
        }
        object Save(string slot, int letters, long? revision = null) => new { slot, data = new string('b', letters), revision };

        var small = (await player.AskAsync(work, "saves.save", Save("main", 500))).GetProperty("revision").GetInt64();
        Assert.Equal("full", await player.RefusedAsync(work, "saves.save", Save("more", 600)));
        // A slot can't grow past it either, and stays as it was. One that changed says so, and one can get smaller.
        Assert.Equal("full", await player.RefusedAsync(work, "saves.save", Save("main", 1100, small)));
        Assert.Equal("conflict", await player.RefusedAsync(work, "saves.save", Save("main", 1100, small + 1)));
        Assert.Equal(500, (await player.AskAsync(work, "saves.load", new { slot = "main" })).GetProperty("data").GetString()!.Length);
        await player.AskAsync(work, "saves.save", Save("main", 900, small));
        await somebody.AskAsync(work, "saves.save", Save("main", 1100));
    }

    /// <summary>What a work saves, it gets back: every number as it was written, and texts with a zero character too.</summary>
    [PostgresFact]
    public async Task Whatever_a_work_saves_loads_and_exports_exactly_as_it_was_sent()
    {
        const string data = """{"b":1.10,"a":"moon \ud83c\udf19","🌙":"zero \u0000","a b":[1e2,{"é":"\u00e9"}],"b2":-0}""";
        await using var people = await TeamPeople.CreateAsync();
        var work = await SeedAsync(people);
        var player = people.As("player-1");
        async Task<JsonElement> AskAsync(string service, string with)
        {
            var (result, error) = await player.RequestAsync(work, $$"""{"service":"{{service}}","with":{{with}}}""");
            Assert.Null(error);
            return result!.Value;
        }
        void Same(JsonElement found)
        {
            Assert.True(JsonElement.DeepEquals(JsonElement.Parse(data), found), found.GetRawText());
            Assert.Equal(("1.10", "1e2", "-0"), (found.GetProperty("b").GetRawText(), found.GetProperty("a b")[0].GetRawText(),
                found.GetProperty("b2").GetRawText()));
        }

        await AskAsync("saves.save", $$"""{"slot":"main","revision":null,"data":{{data}}}""");
        Same((await AskAsync("saves.load", """{"slot":"main"}""")).GetProperty("data"));
        Same((await player.GetFromJsonAsync<JsonElement>($"/api/me/saves/{work}/main")).GetProperty("data"));
        Assert.Contains($"\"data\":{data}", await player.GetStringAsync("/api/me/saves/export"));

        // Settings and the messages of a room take the same way.
        await AskAsync("settings.update", """{"changes":{"label":"moon \ud83c\udf19","size":1.50}}""");
        var settings = (await AskAsync("settings.update", """{"changes":{"other":true}}""")).GetProperty("settings");
        Assert.Equal(("moon 🌙", "1.50"), (settings.GetProperty("label").GetString(), settings.GetProperty("size").GetRawText()));
        var room = (await AskAsync("rooms.create", "{}")).GetProperty("roomId").GetGuid();
        await AskAsync("rooms.send", $$"""{"roomId":"{{room}}","requestId":"r-1","data":{{data}}}""");
        await AskAsync("rooms.send", $$"""{"roomId":"{{room}}","requestId":"r-1","data":{{data}}}""");
        var messages = (await AskAsync("rooms.read", $$"""{"roomId":"{{room}}","after":0}""")).GetProperty("messages");
        Same(Assert.Single(messages.EnumerateArray()).GetProperty("data"));
    }

    [PostgresFact]
    public async Task Saves_are_exported_and_deleted_per_work_or_all_after_hiding_or_a_lapsed_plan()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1", "pub@example.com");
        var player = people.As("player-1", "player@example.com");
        var workspace = await PlayableWorks.PersonalAsync(publisher);
        Guid hidden, lapsed;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            hidden = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Hidden Game");
            lapsed = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Lapsed Game");
            db.WorkSaves.AddRange(Save(hidden, "player-1", "main"), Save(hidden, "player-1", "extra"),
                Save(lapsed, "player-1", "main", "{\"level\":7}"), Save(hidden, "player-2", "main"));
            await db.SaveChangesAsync();
            // A moderator hides one work; the other's workspace loses publishing.
            await db.Works.Where(g => g.Id == hidden).ExecuteUpdateAsync(set => set
                .SetProperty(g => g.HiddenAt, Now));
            people.Accounts.Publishing(workspace, p => p with { CanPublish = false });
        }
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync($"/api/works/{lapsed}")).StatusCode);

        var listed = await player.GetFromJsonAsync<JsonElement[]>("/api/me/saves") ?? [];
        Assert.Equal(3, listed.Length);
        Assert.All(listed, save => Assert.Equal("en", save.GetProperty("language").GetString()));

        var all = await player.GetAsync("/api/me/saves/export");
        Assert.Equal("attachment; filename=ayrport-saves.json", all.Content.Headers.ContentDisposition?.ToString());
        var everything = (await all.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("saves").EnumerateArray()
            .ToList();
        Assert.Equal(3, everything.Count);
        Assert.Contains(everything, s => s.GetProperty("workTitle").GetString() == "Lapsed Game" &&
                                         s.GetProperty("data").GetProperty("level").GetInt32() == 7);

        var one = await player.GetAsync($"/api/me/saves/export?workId={hidden}");
        Assert.Equal($"attachment; filename=ayrport-saves-{hidden:N}.json",
            one.Content.Headers.ContentDisposition?.ToString());
        var oneWork = (await one.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("saves").EnumerateArray()
            .ToList();
        Assert.Equal(["extra", "main"], oneWork.Select(s => s.GetProperty("slot").GetString()!).ToArray());
        Assert.All(oneWork, s => Assert.Equal("Hidden Game", s.GetProperty("workTitle").GetString()));
        await AssertProblemAsync(await player.GetAsync($"/api/me/saves/export?workId={Guid.Empty}"),
            HttpStatusCode.BadRequest, "invalid-request");

        // One work's saves, then again (idempotent): the other work and the other player are untouched.
        Assert.Equal(HttpStatusCode.NoContent, (await player.DeleteAsync($"/api/me/saves/{hidden}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await player.DeleteAsync($"/api/me/saves/{hidden}")).StatusCode);
        var left = await player.GetFromJsonAsync<JsonElement[]>("/api/me/saves") ?? [];
        Assert.Equal(lapsed.ToString(), Assert.Single(left).GetProperty("workId").GetString());
        await using (var db = people.Db())
            Assert.True(await db.WorkSaves.AnyAsync(s => s.WorkId == hidden && s.Subject == "player-2"));

        Assert.Equal(HttpStatusCode.NoContent, (await player.DeleteAsync("/api/me/saves")).StatusCode);
        Assert.Empty(await player.GetFromJsonAsync<JsonElement[]>("/api/me/saves") ?? []);
        await AssertProblemAsync(await player.GetAsync($"/api/me/saves/{lapsed}/main"), HttpStatusCode.NotFound,
            "save-not-found");
        Assert.Equal(HttpStatusCode.NoContent, (await player.DeleteAsync("/api/me/saves")).StatusCode);
        await using (var db = people.Db())
            Assert.Equal(1, await db.WorkSaves.CountAsync());
    }

    [PostgresFact]
    public async Task Deleting_my_data_needs_my_email_typed_again_and_is_rate_limited()
    {
        await using var people = await TeamPeople.CreateAsync((connection, subject, claims) => new AyrportApiFactory(
            new() { ["ConnectionStrings:Database"] = connection, ["RateLimits:Sensitive"] = "5" },
            configure: builder => builder.UseTestSubject(subject, claims)));
        var player = people.As("player-1", "player@example.com");
        await using (var db = people.Db())
        {
            var work = await PlayableWorks.SeedAsync(db, people.Accounts.Personal("pub-1"), WorkAudience.Public);
            db.WorkSaves.Add(Save(work, "player-1", "main"));
            await db.SaveChangesAsync();
        }

        await AssertProblemAsync(await player.PostAsJsonAsync("/api/me/data/delete", new { }),
            HttpStatusCode.BadRequest, "invalid-request");
        await AssertProblemAsync(await DeleteMyDataAsync(player, "someone@example.com"), HttpStatusCode.BadRequest,
            "confirmation-mismatch");
        await AssertProblemAsync(await DeleteMyDataAsync(player, "player"), HttpStatusCode.BadRequest,
            "confirmation-mismatch");
        await using (var db = people.Db())
            Assert.True(await db.WorkSaves.AnyAsync(s => s.Subject == "player-1"));

        // The subject also confirms (a person without an email address); the address is matched in any case.
        Assert.Equal(HttpStatusCode.OK, (await DeleteMyDataAsync(player, " PLAYER@example.com ")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMyDataAsync(player, "player-1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await DeleteMyDataAsync(player, "player-1")).StatusCode);
    }

    [PostgresFact]
    public async Task Deleting_my_data_removes_it_ends_access_at_once_and_repeats_as_a_no_op()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1", "pub@example.com", name: "Pat Publisher");
        var player = people.As("player-1", "Player@Example.com", name: "Ada Player");
        var other = people.As("player-2", "other@example.com");

        // A public work, one shared with the player, one they are invited to, and one in their own workspace.
        var publisherHome = await PlayableWorks.PersonalAsync(publisher);
        var playerHome = await PlayableWorks.PersonalAsync(player);
        Guid publicWork, sharedWork, invitedWork, mine;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(publisherHome);
            people.Accounts.Publish(playerHome);
            publicWork = await PlayableWorks.SeedAsync(db, publisherHome, WorkAudience.Public);
            sharedWork = await PlayableWorks.SeedAsync(db, publisherHome, WorkAudience.People);
            invitedWork = await PlayableWorks.SeedAsync(db, publisherHome, WorkAudience.People);
            mine = await PlayableWorks.SeedAsync(db, playerHome, WorkAudience.Public, title: "Ada's Game");
            db.WorkPlayGrants.Add(new WorkPlayGrantRecord
            {
                Id = Guid.NewGuid(), WorkId = sharedWork, Subject = "player-1", Email = "player@example.com"
            });
            await db.SaveChangesAsync();
        }
        var shareInvitation = await publisher.PostAsJsonAsync(
            $"/api/workspaces/{publisherHome}/works/{invitedWork}/people/invitations", new { email = "player@example.com" });
        Assert.Equal(HttpStatusCode.Created, shareInvitation.StatusCode);
        // One the player sent for their own work stays, without their name.
        Assert.Equal(HttpStatusCode.Created, (await player.PostAsJsonAsync(
            $"/api/workspaces/{playerHome}/works/{mine}/people/invitations", new { email = "guest@example.com" }))
            .StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync($"/api/works/{sharedWork}")).StatusCode);

        Guid launch, ownRoom, theirRoom;
        await using (var db = people.Db())
        {
            db.WorkSaves.AddRange(Save(publicWork, "player-1", "main"), Save(mine, "player-2", "main"));
            db.WorkSettings.Add(new WorkSettingsRecord
            {
                WorkId = publicWork, Subject = "player-1", DataJson = "{\"volume\":3}", UpdatedAt = Now
            });
            db.WorkScores.Add(new WorkScoreRecord
            {
                WorkId = sharedWork, Board = "main", Subject = "player-1",
                PlayerId = WorkPlayerIds.For(sharedWork, "player-1"), Score = 42, UpdatedAt = Now
            });
            launch = Guid.NewGuid();
            db.WorkLaunches.Add(new WorkLaunchRecord
            {
                Id = launch, WorkId = sharedWork, ReleaseId = Guid.Empty, Subject = "player-1",
                TicketHash = new string('d', 64), TicketExpiresAt = Now.AddMinutes(1)
            });
            ownRoom = Guid.NewGuid();
            theirRoom = Guid.NewGuid();
            AddRoom(db, ownRoom, sharedWork, "player-1");
            AddRoom(db, theirRoom, sharedWork, "player-2");
            db.WorkSocketTickets.Add(new WorkSocketTicketRecord
            {
                Hash = new string('e', 64), WorkId = sharedWork, RoomId = theirRoom, Subject = "player-1",
                ExpiresAt = Now.AddSeconds(30)
            });
            await db.SaveChangesAsync();
        }

        var response = await DeleteMyDataAsync(player, "player@example.com");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
        var deleted = answer.GetProperty("deleted");
        Assert.Equal((1, 1, 1, 2, 1, 1, 1), (deleted.GetProperty("saves").GetInt32(),
            deleted.GetProperty("settings").GetInt32(), deleted.GetProperty("scores").GetInt32(),
            deleted.GetProperty("rooms").GetInt32(), deleted.GetProperty("playGrants").GetInt32(),
            deleted.GetProperty("invitations").GetInt32(), deleted.GetProperty("launches").GetInt32()));

        // Repeating it finds nothing more.
        var again = await DeleteMyDataAsync(player, "player@example.com");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var nothing = (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted");
        Assert.All(nothing.EnumerateObject(), p => Assert.Equal(0, p.Value.GetInt32()));

        // Access ends at once: the shared work is gone for them, and so is the open launch.
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync($"/api/works/{sharedWork}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync($"/api/works/{sharedWork}/launch", new { }))
            .StatusCode);
        Assert.Empty(await player.GetFromJsonAsync<JsonElement[]>("/api/share-invitations") ?? []);

        await using (var db = people.Db())
        {
            Assert.False(await db.WorkSaves.AnyAsync(x => x.Subject == "player-1"));
            Assert.False(await db.WorkSettings.AnyAsync(x => x.Subject == "player-1"));
            Assert.False(await db.WorkScores.AnyAsync(x => x.Subject == "player-1"));
            Assert.False(await db.WorkPlayGrants.AnyAsync(x => x.Subject == "player-1"));
            Assert.False(await db.WorkLaunches.AnyAsync(x => x.Id == launch));
            Assert.False(await db.WorkSocketTickets.AnyAsync(x => x.Subject == "player-1"));
            Assert.False(await db.WorkShareInvitations.AnyAsync(x => x.Email == "player@example.com"));
            Assert.Null((await db.WorkShareInvitations.AsNoTracking().SingleAsync(x => x.Email == "guest@example.com"))
                .InvitedByName);

            // Rooms: their presence and messages are gone; the room they made stays for the other player.
            var own = await db.WorkRooms.AsNoTracking().SingleAsync(r => r.Id == ownRoom);
            var theirs = await db.WorkRooms.AsNoTracking().SingleAsync(r => r.Id == theirRoom);
            Assert.Equal(("", "player-2"), (own.Creator, theirs.Creator));
            foreach (var room in new[] { own, theirs })
            {
                Assert.Equal(["player-2"], await db.WorkRoomPlayers.Where(p => p.RoomId == room.Id)
                    .Select(p => p.Subject).ToArrayAsync());
                Assert.Equal([WorkPlayerIds.For(sharedWork, "player-2")], await db.WorkRoomMessages
                    .Where(m => m.RoomId == room.Id).OrderBy(m => m.Sequence).Select(m => m.PlayerId).ToArrayAsync());
            }

            // Their workspace and its works are Accounts' to end, with the account.
            var kept = await db.Works.AsNoTracking().SingleAsync(g => g.Id == mine);
            Assert.Equal((true, (DateTimeOffset?)null), (kept.IsPublished, kept.RetiredAt));
        }
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync($"/api/works/{mine}")).StatusCode);
    }

    /// <summary>A public title of a team that has rooms.</summary>
    private static async Task<Guid> SeedAsync(TeamPeople people)
    {
        var team = people.Accounts.Team("makers", "maker");
        people.Accounts.Publish(team);
        await using var db = people.Db();
        return await PlayableWorks.SeedAsync(db, team, WorkAudience.Public,
            change: says => says with { Uses = [WorkServiceRequests.Rooms] });
    }

    private static void AddRoom(AyrportDbContext db, Guid id, Guid work, string creator)
    {
        db.WorkRooms.Add(new WorkRoomRecord { Id = id, WorkId = work, Creator = creator, ExpiresAt = Now.AddHours(2),
            Sequence = 2 });
        db.WorkRoomPlayers.AddRange(new WorkRoomPlayerRecord { RoomId = id, Subject = "player-1", SeenAt = Now },
            new WorkRoomPlayerRecord { RoomId = id, Subject = "player-2", SeenAt = Now });
        db.WorkRoomMessages.AddRange(
            new WorkRoomMessageRecord { RoomId = id, Sequence = 1, PlayerId = WorkPlayerIds.For(work, "player-1"),
                RequestId = "r1", DataJson = "{\"text\":\"hi\"}" },
            new WorkRoomMessageRecord { RoomId = id, Sequence = 2, PlayerId = WorkPlayerIds.For(work, "player-2"),
                RequestId = "r2", DataJson = "{\"text\":\"yo\"}" });
    }
}
