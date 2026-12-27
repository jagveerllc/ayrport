using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.GameServices;
using Ayrport.Application.Players;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

/// <summary>
/// Player names (docs/contracts.md, "Player names"), against PostgreSQL: opt-in, shown in leaderboards and the game
/// page's top ten, and erased with the player's data.
/// </summary>
public sealed class PlayerNamesPostgresTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task Players_show_their_handle_only_when_they_choose_to()
    {
        await using var people = await TeamPeople.CreateAsync();
        var player = people.As("player-1", "player@example.com");
        const string mine = "/api/me/player-name";

        var none = await player.GetAsync(mine);
        Assert.Equal("no-store", none.Headers.CacheControl?.ToString());
        Assert.Equal(new PlayerNameView(false, null), await none.Content.ReadFromJsonAsync<PlayerNameView>());
        await TeamPeople.AssertProblemAsync(await player.PutAsJsonAsync(mine, new { }),
            HttpStatusCode.BadRequest, "invalid-request");

        var handle = people.Accounts.Handle("player-1");
        for (var twice = 0; twice < 2; twice++)
            Assert.Equal(new PlayerNameView(true, handle), await SetAsync(player, true));

        // Without a handle there is nothing to show, and a moderator's decision takes the name away.
        await using var db = people.Db();
        await db.HideAsync(people.Accounts.Personal("player-1"));
        Assert.Equal(new PlayerNameView(true, null), await player.GetFromJsonAsync<PlayerNameView>(mine));
        await TeamPeople.AssertProblemAsync(await player.PutAsJsonAsync(mine, new { shown = true }),
            HttpStatusCode.Forbidden, "profile-hidden");

        for (var twice = 0; twice < 2; twice++)
            Assert.Equal(new PlayerNameView(false, null), await SetAsync(player, false));
        Assert.False(await db.NamedPlayers.AnyAsync());
    }

    private static async Task<PlayerNameView?> SetAsync(HttpClient player, bool shown)
    {
        var set = await player.PutAsJsonAsync("/api/me/player-name", new { shown });
        Assert.True(set.IsSuccessStatusCode, await set.Content.ReadAsStringAsync());
        return await set.Content.ReadFromJsonAsync<PlayerNameView>();
    }

    [PostgresFact]
    public async Task Names_reach_leaderboards_and_the_game_pages_top_ten_and_go_with_the_players_data()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1", "pub@example.com");
        var player = people.As("player-1", "player@example.com");
        var workspace = await PlayableGames.PersonalAsync(publisher);
        Guid game;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
            var made = new GameBoardStore(db, new PlayerNameStore(db, db.People()));
            await made.SaveAsync(game, "lap", new BoardSettings(null, BoardOrders.Ascending, BoardFormats.Time, 0), T0);
            await made.SaveAsync(game, "coins", BoardSettings.Default, T0);
            var scores = new GameScoreStore(db, new PlayerNameStore(db, db.People()));
            for (var n = 1; n <= 12; n++)
                await scores.SubmitAsync(new GameServiceCaller(game, $"player-{n}", false), "lap",
                    n is 3 or 4 ? 3_000 : n * 1_000, T0.AddSeconds(n));
            await scores.SubmitAsync(new GameServiceCaller(game, "player-1", false), "coins", 5, T0);
        }
        await SetAsync(player, true);
        await SetAsync(people.As("player-3"), true);
        var (ada, grace) = (people.Accounts.Handle("player-1"), people.Accounts.Handle("player-3"));

        // The game page: each board's top ten by name, anonymous without one; the caller's own entry is marked.
        var boards = (await player.GetFromJsonAsync<JsonElement>($"/api/games/{game}/scores")).EnumerateArray()
            .ToDictionary(b => b.GetProperty("board").GetString()!);
        var lap = boards["lap"].GetProperty("top").EnumerateArray().ToList();
        Assert.Equal(GameBoards.TopSize, lap.Count);
        Assert.Equal([1, 2, 3, 3, 5, 6, 7, 8, 9, 10], lap.Select(e => e.GetProperty("rank").GetInt32()));
        Assert.Equal([1_000L, 2_000, 3_000, 3_000, 5_000], lap.Take(5).Select(e => e.GetProperty("score").GetInt64()));
        Assert.Equal((ada, true), (Handle(lap[0]), lap[0].GetProperty("mine").GetBoolean()));
        Assert.Equal((grace, false), (Handle(lap[2]), lap[2].GetProperty("mine").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, lap[1].GetProperty("player").ValueKind);
        Assert.All(lap, e => Assert.False(e.TryGetProperty("playerId", out _)));
        Assert.Single(boards["coins"].GetProperty("top").EnumerateArray());

        // The game's leaderboard carries names next to the per-game ids.
        await using (var db = people.Db())
        {
            var top = await new GameScoreStore(db, new PlayerNameStore(db, db.People())).TopAsync(game, false, "lap",
                new BoardSettings(null, BoardOrders.Ascending, BoardFormats.Time, 0), 3, "player-2");
            Assert.Equal([ada, null, grace], top.Select(s => s.Name));
            Assert.Equal(GamePlayerIds.For(game, "player-1"), top[0].PlayerId);

            // Whoever blocked a player doesn't read their name.
            await people.As("player-2").GetAsync("/api/me/player-name");
            await db.RelateAsync(people.Accounts.Personal("player-2"), RelationKinds.Block, people.Accounts.Personal("player-1"));
            top = await new GameScoreStore(db, new PlayerNameStore(db, db.People())).TopAsync(game, false, "lap",
                new BoardSettings(null, BoardOrders.Ascending, BoardFormats.Time, 0), 3, "player-2");
            Assert.Equal([null, null, grace], top.Select(s => s.Name));
        }

        // On a title that only some people know of, a name leads nowhere: its page would tell others.
        await using (var db = people.Db())
            await db.Games.ExecuteUpdateAsync(set => set.SetProperty(g => g.Audience, GameAudience.Unlisted));
        var unlisted = (await player.GetFromJsonAsync<JsonElement>($"/api/games/{game}/scores"))[1].GetProperty("top")[0]
            .GetProperty("player");
        Assert.Equal((null, "@" + ada), (unlisted.GetProperty("handle").GetString(), unlisted.GetProperty("name").GetString()));

        // Deleting the player's data removes their name.
        Assert.Equal(HttpStatusCode.OK, (await player.PostAsJsonAsync("/api/me/data/delete",
            new { confirm = "player@example.com" })).StatusCode);
        await using (var db = people.Db())
        {
            Assert.False(await db.NamedPlayers.AnyAsync(n => n.Subject == "player-1"));
            Assert.True(await db.NamedPlayers.AnyAsync(n => n.Subject == "player-3"));
        }
    }

    private static string? Handle(JsonElement entry) => entry.GetProperty("player").GetProperty("handle").GetString();
}
