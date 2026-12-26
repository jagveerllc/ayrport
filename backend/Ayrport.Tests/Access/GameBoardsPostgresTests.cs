using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

/// <summary>
/// A game's scoreboards on its page (<c>GET /api/games/{gameId}/scores</c>), against PostgreSQL: each published
/// board's players and best score, the caller's own best and rank, never the preview's scores, and the game's own
/// access.
/// </summary>
public sealed class GameBoardsPostgresTests
{
    private static GameScoreRecord Score(Guid game, string board, string subject, long score, bool preview = false) =>
        new()
        {
            GameId = game, Preview = preview, Board = board, Subject = subject, PlayerId = "p-" + subject,
            Score = score, UpdatedAt = DateTimeOffset.UtcNow
        };

    private static GameBoardRecord Board(Guid game, string board, string order = "descending",
        string format = "integer", string? title = null) => new()
    {
        GameId = game, Board = board, Title = title, Order = order, Format = format, CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow
    };

    [PostgresFact]
    public async Task Boards_show_totals_and_the_callers_own_standing_with_the_games_access()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1", "pub@example.com");
        var player = people.As("player-1", "player@example.com");
        var newcomer = people.As("player-9", "new@example.com");
        await using var anonymousHost = new AyrportApiFactory(
            new() { ["ConnectionStrings:Database"] = people.ConnectionString },
            configure: builder => builder.UseTestSubject(null)) { Accounts = people.Accounts };
        var anonymous = anonymousHost.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var workspace = await PlayableGames.PersonalAsync(publisher);
        Guid game, hidden;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
            hidden = await PlayableGames.SeedAsync(db, workspace, GameAudience.Private);
            db.GameBoards.AddRange(Board(game, "distance"), Board(game, "coins"), Board(game, "secret"),
                Board(game, "empty"), Board(game, "lap", "ascending", "time", "Fastest lap"), Board(hidden, "distance"));
            db.GameScores.AddRange(
                Score(game, "lap", "player-1", 61_000), Score(game, "lap", "player-2", 59_000),
                Score(game, "distance", "player-1", 300), Score(game, "distance", "player-2", 500),
                Score(game, "distance", "player-3", 300), Score(game, "distance", "player-4", 100),
                Score(game, "coins", "player-2", 7),
                // The publisher's preview scores stay out of the page.
                Score(game, "distance", "pub-1", 9_999, preview: true), Score(game, "secret", "pub-1", 1, preview: true),
                Score(hidden, "distance", "player-1", 1));
            await db.SaveChangesAsync();
        }

        var mine = await player.GetAsync($"/api/games/{game}/scores");
        Assert.Equal("no-store", mine.Headers.CacheControl?.ToString());
        var boards = (await mine.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        // Boards without published scores ("secret" has only the preview's, "empty" none) stay off the page.
        Assert.Equal(["coins", "distance", "lap"], boards.Select(b => b.GetProperty("board").GetString()!).ToArray());
        var coins = boards[0];
        Assert.Equal(("Coins", "descending", "integer", 0), (coins.GetProperty("title").GetString(),
            coins.GetProperty("order").GetString(), coins.GetProperty("format").GetString(),
            coins.GetProperty("decimals").GetInt32()));
        // Lower wins on an ascending board: its top is the lowest, and the caller is second of two.
        var lap = boards[2];
        Assert.Equal(("Fastest lap", "ascending", "time"), (lap.GetProperty("title").GetString(),
            lap.GetProperty("order").GetString(), lap.GetProperty("format").GetString()));
        Assert.Equal((2, 59_000L, 61_000L, 2), (lap.GetProperty("players").GetInt32(),
            lap.GetProperty("topScore").GetInt64(), lap.GetProperty("myScore").GetInt64(),
            lap.GetProperty("myRank").GetInt32()));
        Assert.Equal((1, 7L), (coins.GetProperty("players").GetInt32(), coins.GetProperty("topScore").GetInt64()));
        Assert.Equal(JsonValueKind.Null, coins.GetProperty("myScore").ValueKind);
        Assert.Equal(JsonValueKind.Null, coins.GetProperty("myRank").ValueKind);
        var distance = boards[1];
        Assert.Equal((4, 500L), (distance.GetProperty("players").GetInt32(), distance.GetProperty("topScore").GetInt64()));
        // A tie shares the rank: one player above, so second.
        Assert.Equal((300L, 2), (distance.GetProperty("myScore").GetInt64(), distance.GetProperty("myRank").GetInt32()));

        var seen = (await anonymous.GetFromJsonAsync<JsonElement>($"/api/games/{game}/scores")).EnumerateArray().ToList();
        Assert.Equal(3, seen.Count);
        Assert.All(seen, b => Assert.Equal(JsonValueKind.Null, b.GetProperty("myScore").ValueKind));
        Assert.Equal(3, (await newcomer.GetFromJsonAsync<JsonElement>($"/api/games/{game}/scores")).GetArrayLength());

        // The game's own access: a private game is not found for its players, and so is a game that doesn't exist.
        await TeamPeople.AssertProblemAsync(await player.GetAsync($"/api/games/{hidden}/scores"),
            HttpStatusCode.NotFound, "not-found");
        await TeamPeople.AssertProblemAsync(await anonymous.GetAsync($"/api/games/{Guid.NewGuid()}/scores"),
            HttpStatusCode.NotFound, "not-found");
    }

    [PostgresFact]
    public async Task Editors_set_and_delete_boards_in_the_studio()
    {
        await using var people = await TeamPeople.CreateAsync();
        var owner = people.As("owner-1", "owner@example.com");
        var viewer = people.As("viewer-1", "viewer@example.com");
        var stranger = people.As("stranger-1", "stranger@example.com");
        var team = people.Accounts.Team("boards-team", "owner-1");
        people.Accounts.Join(team, "viewer-1", WorkspaceRole.Viewer);
        Guid game;
        await using (var db = people.Db())
        {
            game = await PlayableGames.SeedAsync(db, team, GameAudience.Public);
            people.Accounts.Publish(team);
            db.GameBoards.Add(Board(game, "coins"));
            db.GameScores.AddRange(Score(game, "coins", "player-1", 5), Score(game, "coins", "pub-1", 9, preview: true));
            await db.SaveChangesAsync();
        }
        var boards = $"/api/workspaces/{team}/games/{game}/boards";

        var listed = await owner.GetAsync(boards);
        Assert.Equal("no-store", listed.Headers.CacheControl?.ToString());
        var coins = Assert.Single((await listed.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
        Assert.Equal(("coins", JsonValueKind.Null, "descending", 1, 1), (coins.GetProperty("board").GetString(),
            coins.GetProperty("title").ValueKind, coins.GetProperty("order").GetString(),
            coins.GetProperty("players").GetInt32(), coins.GetProperty("previewPlayers").GetInt32()));

        // A new board, made before any score; titles are trimmed.
        var saved = await owner.PutAsJsonAsync($"{boards}/best_time",
            new { title = "  Best time ", order = "ascending", format = "time" });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        await using (var db = people.Db())
        {
            var board = await db.GameBoards.SingleAsync(b => b.GameId == game && b.Board == "best_time");
            Assert.Equal("Best time", board.Title);
            var updated = await db.Games.SingleAsync(g => g.Id == game);
            Assert.Equal(updated.MetadataRevision, updated.LiveMetadataRevision);
        }
        var lap = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("best_time", "Best time", "ascending", "time", 0, 0), (lap.GetProperty("board").GetString(),
            lap.GetProperty("title").GetString(), lap.GetProperty("order").GetString(),
            lap.GetProperty("format").GetString(), lap.GetProperty("decimals").GetInt32(),
            lap.GetProperty("players").GetInt32()));
        var money = await owner.PutAsJsonAsync($"{boards}/coins",
            new { title = (string?)null, order = "descending", format = "decimal", decimals = 2 });
        Assert.Equal(2, (await money.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("decimals").GetInt32());

        foreach (var body in new object[]
                 {
                     new { order = "sideways", format = "integer" }, new { order = "ascending", format = "kilos" },
                     new { order = "ascending", format = "decimal", decimals = 0 },
                     new { order = "ascending", format = "decimal", decimals = 5 },
                     new { order = "ascending", format = "integer", decimals = 2 },
                     new { title = "Line\nbreak", order = "ascending", format = "integer" },
                     new { title = new string('x', 41), order = "ascending", format = "integer" }
                 })
            await TeamPeople.AssertProblemAsync(await owner.PutAsJsonAsync($"{boards}/coins", body),
                HttpStatusCode.BadRequest, "invalid-request");
        await TeamPeople.AssertProblemAsync(await owner.PutAsJsonAsync($"{boards}/no%20spaces",
            new { order = "ascending", format = "integer" }), HttpStatusCode.BadRequest, "invalid-request");

        // Strangers find nothing; a Viewer has no boards to read and is told that changing them takes a publishing role.
        foreach (var (client, status, code) in new[]
                 {
                     (viewer, HttpStatusCode.Forbidden, "publisher-role-required"),
                     (stranger, HttpStatusCode.NotFound, "not-found")
                 })
        {
            await TeamPeople.AssertProblemAsync(await client.GetAsync(boards), HttpStatusCode.NotFound, "not-found");
            await TeamPeople.AssertProblemAsync(await client.PutAsJsonAsync($"{boards}/coins",
                new { order = "ascending", format = "integer" }), status, code);
            await TeamPeople.AssertProblemAsync(await client.DeleteAsync($"{boards}/coins"), status, code);
        }
        await TeamPeople.AssertProblemAsync(await owner.GetAsync($"/api/workspaces/{team}/games/{Guid.NewGuid()}/boards"),
            HttpStatusCode.NotFound, "not-found");

        // The 32-board limit counts the studio's boards with the games'.
        for (var n = 0; n < 30; n++)
            Assert.True((await owner.PutAsJsonAsync($"{boards}/b{n}", new { order = "descending", format = "integer" }))
                .IsSuccessStatusCode);
        await TeamPeople.AssertProblemAsync(await owner.PutAsJsonAsync($"{boards}/one-too-many",
            new { order = "descending", format = "integer" }), HttpStatusCode.Conflict, "board-limit");
        Assert.True((await owner.PutAsJsonAsync($"{boards}/b0", new { order = "ascending", format = "integer" }))
            .IsSuccessStatusCode);

        // A moderation hold freezes the boards: the editor sees them but changes nothing.
        await using (var db = people.Db())
            await db.Games.Where(g => g.Id == game).ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Equal(32, (await owner.GetFromJsonAsync<JsonElement>(boards)).GetArrayLength());
        await TeamPeople.AssertProblemAsync(await owner.PutAsJsonAsync($"{boards}/b1",
            new { order = "ascending", format = "integer" }), HttpStatusCode.Conflict, "title-hidden");
        await TeamPeople.AssertProblemAsync(await owner.DeleteAsync($"{boards}/coins"), HttpStatusCode.Conflict,
            "title-hidden");
        await using (var db = people.Db())
            await db.Games.Where(g => g.Id == game).ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, (DateTimeOffset?)null));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{boards}/coins")).StatusCode);
        await TeamPeople.AssertProblemAsync(await owner.DeleteAsync($"{boards}/coins"), HttpStatusCode.NotFound,
            "not-found");
        await using (var db = people.Db())
            Assert.False(await db.GameScores.AnyAsync(s => s.GameId == game && s.Board == "coins"));
        Assert.Equal(31, (await owner.GetFromJsonAsync<JsonElement>(boards)).GetArrayLength());
    }
}
