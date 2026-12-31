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
/// A work's scoreboards on its page (<c>GET /api/works/{workId}/scores</c>), against PostgreSQL: each published
/// board's players and best score, the caller's own best and rank, never the preview's scores, and the work's own
/// access.
/// </summary>
public sealed class WorkBoardsPostgresTests
{
    private static WorkScoreRecord Score(Guid work, string board, string subject, long score, bool preview = false) =>
        new()
        {
            WorkId = work, Preview = preview, Board = board, Subject = subject, PlayerId = "p-" + subject,
            Score = score, UpdatedAt = DateTimeOffset.UtcNow
        };

    private static WorkBoardRecord Board(Guid work, string board, string order = "descending",
        string format = "integer", string? title = null) => new()
    {
        WorkId = work, Board = board, Title = title, Order = order, Format = format, CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow
    };

    [PostgresFact]
    public async Task Boards_show_totals_and_the_callers_own_standing_with_the_works_access()
    {
        await using var people = await TeamPeople.CreateAsync();
        var publisher = people.As("pub-1", "pub@example.com");
        var player = people.As("player-1", "player@example.com");
        var newcomer = people.As("player-9", "new@example.com");
        await using var anonymousHost = new AyrportApiFactory(
            new() { ["ConnectionStrings:Database"] = people.ConnectionString },
            configure: builder => builder.UseTestSubject(null)) { Accounts = people.Accounts };
        var anonymous = anonymousHost.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var workspace = await PlayableWorks.PersonalAsync(publisher);
        Guid work, hidden;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
            hidden = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Private);
            db.WorkBoards.AddRange(Board(work, "distance"), Board(work, "coins"), Board(work, "secret"),
                Board(work, "empty"), Board(work, "lap", "ascending", "time", "Fastest lap"), Board(hidden, "distance"));
            db.WorkScores.AddRange(
                Score(work, "lap", "player-1", 61_000), Score(work, "lap", "player-2", 59_000),
                Score(work, "distance", "player-1", 300), Score(work, "distance", "player-2", 500),
                Score(work, "distance", "player-3", 300), Score(work, "distance", "player-4", 100),
                Score(work, "coins", "player-2", 7),
                // The publisher's preview scores stay out of the page.
                Score(work, "distance", "pub-1", 9_999, preview: true), Score(work, "secret", "pub-1", 1, preview: true),
                Score(hidden, "distance", "player-1", 1));
            await db.SaveChangesAsync();
        }

        var mine = await player.GetAsync($"/api/works/{work}/scores");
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

        var seen = (await anonymous.GetFromJsonAsync<JsonElement>($"/api/works/{work}/scores")).EnumerateArray().ToList();
        Assert.Equal(3, seen.Count);
        Assert.All(seen, b => Assert.Equal(JsonValueKind.Null, b.GetProperty("myScore").ValueKind));
        Assert.Equal(3, (await newcomer.GetFromJsonAsync<JsonElement>($"/api/works/{work}/scores")).GetArrayLength());

        // The work's own access: a private work is not found for its players, and so is a work that doesn't exist.
        await TeamPeople.AssertProblemAsync(await player.GetAsync($"/api/works/{hidden}/scores"),
            HttpStatusCode.NotFound, "not-found");
        await TeamPeople.AssertProblemAsync(await anonymous.GetAsync($"/api/works/{Guid.NewGuid()}/scores"),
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
        Guid work;
        await using (var db = people.Db())
        {
            work = await PlayableWorks.SeedAsync(db, team, WorkAudience.Public);
            people.Accounts.Publish(team);
            db.WorkBoards.Add(Board(work, "coins"));
            db.WorkScores.AddRange(Score(work, "coins", "player-1", 5), Score(work, "coins", "pub-1", 9, preview: true));
            await db.SaveChangesAsync();
        }
        var boards = $"/api/workspaces/{team}/works/{work}/boards";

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
            var board = await db.WorkBoards.SingleAsync(b => b.WorkId == work && b.Board == "best_time");
            Assert.Equal("Best time", board.Title);
            var updated = await db.Works.SingleAsync(g => g.Id == work);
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
        await TeamPeople.AssertProblemAsync(await owner.GetAsync($"/api/workspaces/{team}/works/{Guid.NewGuid()}/boards"),
            HttpStatusCode.NotFound, "not-found");

        // The 32-board limit counts the studio's boards with the works'.
        for (var n = 0; n < 30; n++)
            Assert.True((await owner.PutAsJsonAsync($"{boards}/b{n}", new { order = "descending", format = "integer" }))
                .IsSuccessStatusCode);
        await TeamPeople.AssertProblemAsync(await owner.PutAsJsonAsync($"{boards}/one-too-many",
            new { order = "descending", format = "integer" }), HttpStatusCode.Conflict, "board-limit");
        Assert.True((await owner.PutAsJsonAsync($"{boards}/b0", new { order = "ascending", format = "integer" }))
            .IsSuccessStatusCode);

        // A moderation hold freezes the boards: the editor sees them but changes nothing.
        await using (var db = people.Db())
            await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Equal(32, (await owner.GetFromJsonAsync<JsonElement>(boards)).GetArrayLength());
        await TeamPeople.AssertProblemAsync(await owner.PutAsJsonAsync($"{boards}/b1",
            new { order = "ascending", format = "integer" }), HttpStatusCode.Conflict, "title-hidden");
        await TeamPeople.AssertProblemAsync(await owner.DeleteAsync($"{boards}/coins"), HttpStatusCode.Conflict,
            "title-hidden");
        await using (var db = people.Db())
            await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, (DateTimeOffset?)null));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"{boards}/coins")).StatusCode);
        await TeamPeople.AssertProblemAsync(await owner.DeleteAsync($"{boards}/coins"), HttpStatusCode.NotFound,
            "not-found");
        await using (var db = people.Db())
            Assert.False(await db.WorkScores.AnyAsync(s => s.WorkId == work && s.Board == "coins"));
        Assert.Equal(31, (await owner.GetFromJsonAsync<JsonElement>(boards)).GetArrayLength());
    }
}
