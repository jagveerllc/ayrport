using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Application.WorkServices;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

/// <summary>
/// The boards of the active version against PostgreSQL. On the title's page: each one's players and best score, the caller's own best
/// and rank, never those of tests, and the title's own access. In Studio: who sees them, and who makes one begin again.
/// </summary>
public sealed class WorkBoardsPostgresTests
{
    private static readonly WorkBoard[] Boards =
    [
        new("lap", "Fastest lap", "lowest", "time", 0), new("empty", "Empty", "highest", "number", 0),
        new("distance", "Distance", "highest", "number", 2), new("tested", "Only tested", "highest", "number", 0),
        new("coins", "Coins", "highest", "number", 0)
    ];

    private static WorkScoreRecord Score(Guid work, string board, string subject, long score, bool test = false) => new()
    {
        WorkId = work, Test = test, Board = board, Subject = subject, PlayerId = "p-" + subject, Score = score,
        UpdatedAt = DateTimeOffset.UtcNow
    };

    [PostgresFact]
    public async Task The_page_shows_the_boards_of_the_file_with_the_callers_own_standing()
    {
        await using var people = await TeamPeople.CreateAsync();
        var player = people.As("player-1", "player@example.com");
        var team = people.Accounts.Team("boards", "maker");
        people.Accounts.Publish(team);
        Guid work, hidden;
        await using (var db = people.Db())
        {
            work = await PlayableWorks.SeedAsync(db, team, WorkAudience.Public, change: says => says with { Boards = Boards });
            hidden = await PlayableWorks.SeedAsync(db, team, WorkAudience.Private, change: says => says with { Boards = Boards });
            db.WorkScores.AddRange(
                Score(work, "lap", "player-1", 61_000), Score(work, "lap", "player-2", 59_000),
                Score(work, "distance", "player-1", 300), Score(work, "distance", "player-2", 500),
                Score(work, "distance", "player-3", 300), Score(work, "distance", "player-4", 100), Score(work, "coins", "player-2", 7),
                // Neither what makers reached while they tested nor a board that only another version has is on the page.
                Score(work, "distance", "maker", 9_999, test: true), Score(work, "tested", "maker", 1, test: true),
                Score(work, "earlier", "player-1", 1), Score(hidden, "distance", "player-1", 1));
            await db.SaveChangesAsync();
        }
        async Task<JsonElement[]> SeenBy(HttpClient client) =>
            (await client.GetFromJsonAsync<JsonElement[]>($"/api/works/{work}/scores"))!;

        Assert.Equal("no-store", (await player.GetAsync($"/api/works/{work}/scores")).Headers.CacheControl?.ToString());
        // As the file has them and in its order, each with: players, the best, and the caller's own best and rank, where a tie shares one.
        Assert.Equal(
            [
                "lap Fastest lap lowest time 0: 2 59000 61000 2", "distance Distance highest number 2: 4 500 300 2",
                "coins Coins highest number 0: 1 7 - -"
            ], (await SeenBy(player)).Select(Line));
        foreach (var client in new[] { people.Anonymous(), people.As("newcomer") })
            Assert.Equal(["2 59000 - -", "4 500 - -", "1 7 - -"], (await SeenBy(client)).Select(board => Line(board).Split(": ")[1]));

        foreach (var (client, id) in new[] { (player, hidden), (people.Anonymous(), Guid.NewGuid()) })
            await TeamPeople.AssertProblemAsync(await client.GetAsync($"/api/works/{id}/scores"), HttpStatusCode.NotFound, "not-found");
    }

    private static string Line(JsonElement board) => string.Join(' ', new[] { "board", "title", "order", "format" }
            .Select(name => board.GetProperty(name).GetString())) + $" {board.GetProperty("decimals")}: " +
        string.Join(' ', new[] { "players", "topScore", "myScore", "myRank" }.Select(name => board.GetProperty(name))
            .Select(value => value.ValueKind == JsonValueKind.Null ? "-" : value.GetRawText()));

    [PostgresFact]
    public async Task Editors_see_every_board_and_people_who_can_publish_make_one_begin_again()
    {
        await using var people = await TeamPeople.CreateAsync();
        var owner = people.As("owner-1", "owner@example.com");
        var team = people.Accounts.Team("boards-team", "owner-1", ("viewer-1", WorkspaceRole.Viewer));
        people.Accounts.Publish(team);
        Guid work;
        await using (var db = people.Db())
        {
            work = await PlayableWorks.SeedAsync(db, team, WorkAudience.Public, change: says => says with { Boards = Boards });
            db.WorkScores.AddRange(Score(work, "coins", "player-1", 5), Score(work, "coins", "owner-1", 9, test: true),
                Score(work, "distance", "player-1", 5), Score(work, "earlier", "player-1", 5));
            await db.SaveChangesAsync();
        }
        var boards = $"/api/workspaces/{team}/works/{work}/boards";
        async Task<string[]> Players() => [.. (await owner.GetFromJsonAsync<JsonElement[]>(boards))!.Select(board =>
            $"{board.GetProperty("board")} {board.GetProperty("players")} {board.GetProperty("testPlayers")}")];

        Assert.Equal("no-store", (await owner.GetAsync(boards)).Headers.CacheControl?.ToString());
        Assert.Equal(["lap 0 0", "empty 0 0", "distance 1 0", "tested 0 0", "coins 1 1"], await Players());

        // Strangers find nothing. A Viewer has no boards to read, and is told that emptying one takes a publishing role.
        foreach (var (client, status, code) in new[]
                 {
                     (people.As("viewer-1"), HttpStatusCode.Forbidden, "publisher-role-required"),
                     (people.As("stranger-1"), HttpStatusCode.NotFound, "not-found")
                 })
        {
            await TeamPeople.AssertProblemAsync(await client.GetAsync(boards), HttpStatusCode.NotFound, "not-found");
            await TeamPeople.AssertProblemAsync(await client.DeleteAsync($"{boards}/coins/scores"), status, code);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await people.Anonymous().DeleteAsync($"{boards}/coins/scores")).StatusCode);
        foreach (var elsewhere in new[]
                 {
                     $"/api/workspaces/{team}/works/{Guid.NewGuid()}", $"/api/workspaces/{people.Accounts.Personal("owner-1")}/works/{work}"
                 })
        {
            await TeamPeople.AssertProblemAsync(await owner.GetAsync($"{elsewhere}/boards"), HttpStatusCode.NotFound, "not-found");
            await TeamPeople.AssertProblemAsync(await owner.DeleteAsync($"{elsewhere}/boards/coins/scores"),
                HttpStatusCode.NotFound, "not-found");
        }

        // What a moderator hid is seen by its editors and changed by nobody. Neither is it without a right to publish.
        async Task HideAsync(DateTimeOffset? at)
        {
            await using var db = people.Db();
            await db.Works.Where(w => w.Id == work).ExecuteUpdateAsync(set => set.SetProperty(w => w.HiddenAt, at));
        }
        await HideAsync(DateTimeOffset.UtcNow);
        await TeamPeople.AssertProblemAsync(await owner.DeleteAsync($"{boards}/coins/scores"), HttpStatusCode.Conflict, "title-hidden");
        await HideAsync(null);
        people.Accounts.Publish(team, DateTimeOffset.UtcNow.AddMinutes(-1));
        await TeamPeople.AssertProblemAsync(await owner.DeleteAsync($"{boards}/coins/scores"), HttpStatusCode.PaymentRequired,
            "publishing-plan-required");
        people.Accounts.Publish(team);
        Assert.Equal("coins 1 1", (await Players())[^1]);

        // Also one that only an earlier version had. It takes the scores of tests with it, and again is fine.
        foreach (var board in new[] { "coins", "earlier", "coins" })
            Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{boards}/{board}/scores")).StatusCode);
        await using (var db = people.Db())
            Assert.Equal(["distance"], await db.WorkScores.Where(s => s.WorkId == work).Select(s => s.Board).ToListAsync());
        Assert.Equal(["lap 0 0", "empty 0 0", "distance 1 0", "tested 0 0", "coins 0 0"], await Players());
    }
}
