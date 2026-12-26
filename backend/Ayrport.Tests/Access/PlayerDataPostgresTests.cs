using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Players;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using static Ayrport.Tests.TestSupport.TeamPeople;

namespace Ayrport.Tests.Access;

/// <summary>
/// A player's own data, against PostgreSQL: their saves across games, exported and deleted per game or
/// all at once whatever happened to the games; and deleting everything Ayrport keeps about them, which ends their
/// access at once, leaves their workspaces and games to Accounts, and does nothing more when repeated.
/// </summary>
public sealed class PlayerDataPostgresTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static GameSaveRecord Save(Guid game, string subject, string slot, string data = "{\"level\":1}") => new()
    {
        GameId = game, Subject = subject, Slot = slot, DataJson = data, Revision = Guid.NewGuid(), UpdatedAt = Now
    };

    private static Task<HttpResponseMessage> DeleteMyDataAsync(HttpClient client, string? confirm) =>
        client.PostAsJsonAsync("/api/me/data/delete", new { confirm });

    [PostgresFact]
    public async Task An_existing_slot_still_conflicts_when_the_player_is_at_the_save_limit()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1");
        var player = people.As("player-1");
        var workspace = await PlayableGames.PersonalAsync(publisher);
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        db.GameSaves.AddRange(Enumerable.Range(0, SaveSlots.MaxSlots).Select(i => Save(game, "player-1", $"s{i}")));
        await db.SaveChangesAsync();

        // The SDK can merge a newer checkpoint after a conflict. A quota error means it cannot retry.
        async Task<HttpStatusCode> CreateAsync(string slot)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/games/{game}/saves/{slot}")
            {
                Content = JsonContent.Create(new { data = new { level = 2 } })
            };
            request.Headers.IfNoneMatch.Add(System.Net.Http.Headers.EntityTagHeaderValue.Any);
            using var response = await player.SendAsync(request);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.PreconditionFailed, await CreateAsync("s0"));
        Assert.Equal(HttpStatusCode.Conflict, await CreateAsync("other"));
        Assert.Equal(SaveSlots.MaxSlots, await db.GameSaves.CountAsync());
    }

    /// <summary>One account can't fill the database with ten full slots of every title there is.</summary>
    [PostgresFact]
    public async Task What_a_player_saves_in_all_titles_together_has_a_limit()
    {
        await using var people = await TeamPeople.CreateAsync();
        var workspace = await PlayableGames.PersonalAsync(people.As("pub-1"));
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var games = new[]
        {
            await PlayableGames.SeedAsync(db, workspace, GameAudience.Public),
            await PlayableGames.SeedAsync(db, workspace, GameAudience.Public)
        };
        var store = new GameSaveStore(db);
        // Random text, so that the database can't store it much smaller. The limit here is 1 MiB for both titles.
        async Task<(SaveWriteOutcome, Guid)> SaveAsync(string player, int game, string slot, int kib, Guid? replaces = null)
        {
            var data = $"\"{Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(kib * 512))}\"";
            var revision = Guid.NewGuid();
            db.ChangeTracker.Clear();
            return (await store.WriteAsync(new SaveWrite(games[game], player, slot, data, revision, DateTimeOffset.UtcNow,
                replaces, SaveSlots.MaxSlots, 1024 * 1024, null, new string('0', 64), "*")), revision);
        }

        var (first, revision) = await SaveAsync("player-1", 0, "a", 500);
        Assert.Equal(SaveWriteOutcome.Written, first);
        Assert.Equal(SaveWriteOutcome.Written, (await SaveAsync("player-1", 1, "a", 500)).Item1);
        Assert.Equal(SaveWriteOutcome.PlayerLimit, (await SaveAsync("player-1", 1, "b", 700)).Item1);
        // A slot can't grow past it either, and stays as it was. One that exists still conflicts, so that a game can merge.
        Assert.Equal(SaveWriteOutcome.PlayerLimit, (await SaveAsync("player-1", 0, "a", 1000, revision)).Item1);
        Assert.Equal(revision, (await store.GetAsync(games[0], "player-1", "a"))!.Revision);
        Assert.Equal(SaveWriteOutcome.RevisionChanged, (await SaveAsync("player-1", 0, "a", 1000)).Item1);
        // Replacing it with less, and everybody else, goes on.
        Assert.Equal(SaveWriteOutcome.Written, (await SaveAsync("player-1", 0, "a", 1, revision)).Item1);
        Assert.Equal(SaveWriteOutcome.Written, (await SaveAsync("player-2", 1, "b", 700)).Item1);
    }

    /// <summary>
    /// A game can cut a text in the middle of an emoji or keep a zero character. What it saves, it gets back, to the
    /// letter: anything else would keep it from ever loading again.
    /// </summary>
    [PostgresFact]
    public async Task Whatever_a_game_saves_loads_and_exports_exactly_as_it_was_sent()
    {
        const string data = "{\"b\":1.10,\"a\":\"cut \\ud83c\",\"\\ud83c\":\"zero \\u0000\",\"a b\":[1e2,{\"é\":\"\\u00e9\"}],\"b2\":-0}";
        await using var people = await TeamPeople.CreateAsync();
        var workspace = await PlayableGames.PersonalAsync(people.As("pub-1"));
        var player = people.As("player-1", "player@example.com");
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        async Task SaveAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/games/{game}/saves/main");
            request.Content = new StringContent($"{{\"data\":{data},\"requestKey\":\"key-1\"}}",
                System.Text.Encoding.UTF8, "application/json");
            request.Headers.IfNoneMatch.Add(System.Net.Http.Headers.EntityTagHeaderValue.Any);
            using var response = await player.SendAsync(request);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }
        await SaveAsync();
        await SaveAsync(); // The same request again is no conflict.
        Assert.Contains($"\"data\":{data}", await player.GetStringAsync($"/api/games/{game}/saves/main"));
        Assert.Contains($"\"data\":{data}", await player.GetStringAsync("/api/me/saves/export"));

        // A preference and a room message take the same way.
        async Task<string> CallAsync(string method, string payload)
        {
            using var response = await player.PostAsync($"/api/games/{game}/services", new StringContent(
                $"{{\"method\":\"{method}\",\"payload\":{payload}}}", System.Text.Encoding.UTF8, "application/json"));
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, body);
            return body;
        }
        await CallAsync("updatePreferences", "{\"patch\":{\"label\":\"cut \\ud83c\",\"size\":1.50}}");
        await CallAsync("updatePreferences", "{\"patch\":{\"other\":true}}");
        Assert.Contains("{\"label\":\"cut \\ud83c\",\"size\":1.50,\"other\":true}", await CallAsync("loadPreferences", "{}"));

        var room = JsonDocument.Parse(await CallAsync("createRoom", "{}")).RootElement.GetProperty("roomId").GetGuid();
        var message = $"{{\"roomId\":\"{room}\",\"requestId\":\"r-1\",\"data\":{data}}}";
        await CallAsync("sendMessage", message);
        await CallAsync("sendMessage", message);
        var read = await CallAsync("readRoom", $"{{\"roomId\":\"{room}\",\"after\":0}}");
        Assert.Equal(read.IndexOf(data, StringComparison.Ordinal), read.LastIndexOf(data, StringComparison.Ordinal));
        Assert.Contains($"\"data\":{data}", read);
    }

    [PostgresFact]
    public async Task Saves_are_exported_and_deleted_per_game_or_all_after_hiding_or_a_lapsed_plan()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1", "pub@example.com");
        var player = people.As("player-1", "player@example.com");
        var workspace = await PlayableGames.PersonalAsync(publisher);
        Guid hidden, lapsed;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            hidden = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Hidden Game");
            lapsed = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Lapsed Game");
            db.GameSaves.AddRange(Save(hidden, "player-1", "main"), Save(hidden, "player-1", "extra"),
                Save(lapsed, "player-1", "main", "{\"level\":7}"), Save(hidden, "player-2", "main"));
            db.GameSaveMutations.Add(new GameSaveMutationRecord
            {
                GameId = hidden, Subject = "player-1", RequestKey = "k1", Slot = "main",
                DataSha256 = new string('c', 64), Precondition = "*", Revision = Guid.NewGuid(), UpdatedAt = Now,
                CreatedAt = Now
            });
            await db.SaveChangesAsync();
            // A moderator hides one game; the other's workspace loses publishing.
            await db.Games.Where(g => g.Id == hidden).ExecuteUpdateAsync(set => set
                .SetProperty(g => g.HiddenAt, Now));
            people.Accounts.Publishing(workspace, p => p with { CanPublish = false });
        }
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync($"/api/games/{lapsed}")).StatusCode);

        var listed = await player.GetFromJsonAsync<JsonElement[]>("/api/me/saves") ?? [];
        Assert.Equal(3, listed.Length);

        var all = await player.GetAsync("/api/me/saves/export");
        Assert.Equal("attachment; filename=ayrport-saves.json", all.Content.Headers.ContentDisposition?.ToString());
        var everything = (await all.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("saves").EnumerateArray()
            .ToList();
        Assert.Equal(3, everything.Count);
        Assert.Contains(everything, s => s.GetProperty("gameTitle").GetString() == "Lapsed Game" &&
                                         s.GetProperty("data").GetProperty("level").GetInt32() == 7);

        var one = await player.GetAsync($"/api/me/saves/export?gameId={hidden}");
        Assert.Equal($"attachment; filename=ayrport-saves-{hidden:N}.json",
            one.Content.Headers.ContentDisposition?.ToString());
        var oneGame = (await one.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("saves").EnumerateArray()
            .ToList();
        Assert.Equal(["extra", "main"], oneGame.Select(s => s.GetProperty("slot").GetString()!).ToArray());
        Assert.All(oneGame, s => Assert.Equal("Hidden Game", s.GetProperty("gameTitle").GetString()));
        await AssertProblemAsync(await player.GetAsync($"/api/me/saves/export?gameId={Guid.Empty}"),
            HttpStatusCode.BadRequest, "invalid-request");

        // One game's saves, then again (idempotent): the other game and the other player are untouched.
        Assert.Equal(HttpStatusCode.NoContent, (await player.DeleteAsync($"/api/me/saves/{hidden}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await player.DeleteAsync($"/api/me/saves/{hidden}")).StatusCode);
        var left = await player.GetFromJsonAsync<JsonElement[]>("/api/me/saves") ?? [];
        Assert.Equal(lapsed.ToString(), Assert.Single(left).GetProperty("gameId").GetString());
        await using (var db = people.Db())
        {
            Assert.True(await db.GameSaves.AnyAsync(s => s.GameId == hidden && s.Subject == "player-2"));
            Assert.False(await db.GameSaveMutations.AnyAsync(m => m.Subject == "player-1"));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await player.DeleteAsync("/api/me/saves")).StatusCode);
        Assert.Empty(await player.GetFromJsonAsync<JsonElement[]>("/api/me/saves") ?? []);
        await AssertProblemAsync(await player.GetAsync($"/api/me/saves/{lapsed}/main"), HttpStatusCode.NotFound,
            "save-not-found");
        Assert.Equal(HttpStatusCode.NoContent, (await player.DeleteAsync("/api/me/saves")).StatusCode);
        await using (var db = people.Db())
            Assert.Equal(1, await db.GameSaves.CountAsync());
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
            var game = await PlayableGames.SeedAsync(db, people.Accounts.Personal("pub-1"), GameAudience.Public);
            db.GameSaves.Add(Save(game, "player-1", "main"));
            await db.SaveChangesAsync();
        }

        await AssertProblemAsync(await player.PostAsJsonAsync("/api/me/data/delete", new { }),
            HttpStatusCode.BadRequest, "invalid-request");
        await AssertProblemAsync(await DeleteMyDataAsync(player, "someone@example.com"), HttpStatusCode.BadRequest,
            "confirmation-mismatch");
        await AssertProblemAsync(await DeleteMyDataAsync(player, "player"), HttpStatusCode.BadRequest,
            "confirmation-mismatch");
        await using (var db = people.Db())
            Assert.True(await db.GameSaves.AnyAsync(s => s.Subject == "player-1"));

        // The subject also confirms (a person without an email address); the address is matched in any case.
        Assert.Equal(HttpStatusCode.OK, (await DeleteMyDataAsync(player, " PLAYER@example.com ")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMyDataAsync(player, "player-1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await DeleteMyDataAsync(player, "player-1")).StatusCode);
    }

    [PostgresFact]
    public async Task Deleting_my_data_removes_it_ends_access_at_once_and_repeats_as_a_no_op()
    {
        await using var people = await TeamPeople.CreateAsync((connection, subject, claims) =>
            new AyrportApiFactory(new()
            {
                ["ConnectionStrings:Database"] = connection
            }, configure: builder => builder.UseTestSubject(subject, claims)));
        var publisher = people.As("pub-1", "pub@example.com", name: "Pat Publisher");
        var player = people.As("player-1", "Player@Example.com", name: "Ada Player");
        var other = people.As("player-2", "other@example.com");

        // A public game, one shared with the player, one they are invited to, and one in their own workspace.
        var publisherHome = await PlayableGames.PersonalAsync(publisher);
        var playerHome = await PlayableGames.PersonalAsync(player);
        Guid publicGame, sharedGame, invitedGame, mine;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(publisherHome);
            people.Accounts.Publish(playerHome);
            publicGame = await PlayableGames.SeedAsync(db, publisherHome, GameAudience.Public);
            sharedGame = await PlayableGames.SeedAsync(db, publisherHome, GameAudience.People);
            invitedGame = await PlayableGames.SeedAsync(db, publisherHome, GameAudience.People);
            mine = await PlayableGames.SeedAsync(db, playerHome, GameAudience.Public, title: "Ada's Game");
            db.GamePlayGrants.Add(new GamePlayGrantRecord
            {
                Id = Guid.NewGuid(), GameId = sharedGame, Subject = "player-1", Email = "player@example.com"
            });
            await db.SaveChangesAsync();
        }
        var shareInvitation = await publisher.PostAsJsonAsync(
            $"/api/workspaces/{publisherHome}/games/{invitedGame}/people/invitations", new { email = "player@example.com" });
        Assert.Equal(HttpStatusCode.Created, shareInvitation.StatusCode);
        // One the player sent for their own game stays, without their name.
        Assert.Equal(HttpStatusCode.Created, (await player.PostAsJsonAsync(
            $"/api/workspaces/{playerHome}/games/{mine}/people/invitations", new { email = "guest@example.com" }))
            .StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await player.GetAsync($"/api/games/{sharedGame}")).StatusCode);

        Guid launch, ownRoom, theirRoom;
        await using (var db = people.Db())
        {
            db.GameSaves.AddRange(Save(publicGame, "player-1", "main"), Save(mine, "player-2", "main"));
            db.GameSaveMutations.Add(new GameSaveMutationRecord
            {
                GameId = publicGame, Subject = "player-1", RequestKey = "k1", Slot = "main",
                DataSha256 = new string('c', 64), Precondition = "*", Revision = Guid.NewGuid(), UpdatedAt = Now,
                CreatedAt = Now
            });
            db.GamePreferences.Add(new GamePreferencesRecord
            {
                GameId = publicGame, Subject = "player-1", DataJson = "{\"volume\":3}", Revision = 1, UpdatedAt = Now
            });
            db.GameBoards.Add(new GameBoardRecord
            {
                GameId = sharedGame, Board = "main", Order = "descending", Format = "integer", CreatedAt = Now,
                UpdatedAt = Now
            });
            db.GameScores.Add(new GameScoreRecord
            {
                GameId = sharedGame, Board = "main", Subject = "player-1",
                PlayerId = GamePlayerIds.For(sharedGame, "player-1"), Score = 42, UpdatedAt = Now
            });
            launch = Guid.NewGuid();
            db.GameLaunches.Add(new GameLaunchRecord
            {
                Id = launch, GameId = sharedGame, ReleaseId = Guid.Empty, Subject = "player-1",
                TicketHash = new string('d', 64), TicketExpiresAt = Now.AddMinutes(1)
            });
            ownRoom = Guid.NewGuid();
            theirRoom = Guid.NewGuid();
            AddRoom(db, ownRoom, sharedGame, "player-1");
            AddRoom(db, theirRoom, sharedGame, "player-2");
            db.GameSocketTickets.Add(new GameSocketTicketRecord
            {
                Hash = new string('e', 64), GameId = sharedGame, RoomId = theirRoom, Subject = "player-1",
                ExpiresAt = Now.AddSeconds(30)
            });
            await db.SaveChangesAsync();
        }

        var response = await DeleteMyDataAsync(player, "player@example.com");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>();
        var deleted = answer.GetProperty("deleted");
        Assert.Equal((1, 1, 1, 2, 1, 1, 1), (deleted.GetProperty("saves").GetInt32(),
            deleted.GetProperty("preferences").GetInt32(), deleted.GetProperty("scores").GetInt32(),
            deleted.GetProperty("rooms").GetInt32(), deleted.GetProperty("playGrants").GetInt32(),
            deleted.GetProperty("invitations").GetInt32(), deleted.GetProperty("launches").GetInt32()));

        // Repeating it finds nothing more.
        var again = await DeleteMyDataAsync(player, "player@example.com");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var nothing = (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted");
        Assert.All(nothing.EnumerateObject(), p => Assert.Equal(0, p.Value.GetInt32()));

        // Access ends at once: the shared game is gone for them, and so is the open launch.
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync($"/api/games/{sharedGame}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsync($"/api/games/{sharedGame}/launch", null))
            .StatusCode);
        Assert.Empty(await player.GetFromJsonAsync<JsonElement[]>("/api/share-invitations") ?? []);

        await using (var db = people.Db())
        {
            Assert.False(await db.GameSaves.AnyAsync(x => x.Subject == "player-1"));
            Assert.False(await db.GameSaveMutations.AnyAsync(x => x.Subject == "player-1"));
            Assert.False(await db.GamePreferences.AnyAsync(x => x.Subject == "player-1"));
            Assert.False(await db.GameScores.AnyAsync(x => x.Subject == "player-1"));
            Assert.False(await db.GamePlayGrants.AnyAsync(x => x.Subject == "player-1"));
            Assert.False(await db.GameLaunches.AnyAsync(x => x.Id == launch));
            Assert.False(await db.GameSocketTickets.AnyAsync(x => x.Subject == "player-1"));
            Assert.False(await db.GameShareInvitations.AnyAsync(x => x.Email == "player@example.com"));
            Assert.Null((await db.GameShareInvitations.AsNoTracking().SingleAsync(x => x.Email == "guest@example.com"))
                .InvitedByName);

            // Rooms: their presence and messages are gone; the room they made stays for the other player.
            var own = await db.GameRooms.AsNoTracking().SingleAsync(r => r.Id == ownRoom);
            var theirs = await db.GameRooms.AsNoTracking().SingleAsync(r => r.Id == theirRoom);
            Assert.Equal(("", "player-2"), (own.Creator, theirs.Creator));
            foreach (var room in new[] { own, theirs })
            {
                Assert.Equal(["player-2"], await db.GameRoomPlayers.Where(p => p.RoomId == room.Id)
                    .Select(p => p.Subject).ToArrayAsync());
                Assert.Equal([GamePlayerIds.For(sharedGame, "player-2")], await db.GameRoomMessages
                    .Where(m => m.RoomId == room.Id).OrderBy(m => m.Sequence).Select(m => m.PlayerId).ToArrayAsync());
            }

            // Their workspace and its games are Accounts' to end, with the account.
            var kept = await db.Games.AsNoTracking().SingleAsync(g => g.Id == mine);
            Assert.Equal((true, (DateTimeOffset?)null), (kept.IsPublished, kept.RetiredAt));
        }
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync($"/api/games/{mine}")).StatusCode);
    }

    private static void AddRoom(AyrportDbContext db, Guid id, Guid game, string creator)
    {
        db.GameRooms.Add(new GameRoomRecord { Id = id, GameId = game, Creator = creator, ExpiresAt = Now.AddHours(2),
            Sequence = 2 });
        db.GameRoomPlayers.AddRange(new GameRoomPlayerRecord { RoomId = id, Subject = "player-1", SeenAt = Now },
            new GameRoomPlayerRecord { RoomId = id, Subject = "player-2", SeenAt = Now });
        db.GameRoomMessages.AddRange(
            new GameRoomMessageRecord { RoomId = id, Sequence = 1, PlayerId = GamePlayerIds.For(game, "player-1"),
                RequestId = "r1", DataJson = "{\"text\":\"hi\"}" },
            new GameRoomMessageRecord { RoomId = id, Sequence = 2, PlayerId = GamePlayerIds.For(game, "player-2"),
                RequestId = "r2", DataJson = "{\"text\":\"yo\"}" });
    }
}
