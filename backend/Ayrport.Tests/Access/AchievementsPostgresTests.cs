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
/// The achievements of the active version against PostgreSQL: unlocked once for each player, apart for tests, on the title's page with how
/// many have them, and in Studio for its editors.
/// </summary>
public sealed class AchievementsPostgresTests
{
    private static readonly WorkAchievement[] Achievements =
    [
        new("first_win", "First win", "Win a match.", false), new("speedrun", "Speedrun", "Finish in a minute.", false),
        new("cellar", "The cellar", "Find it.", true)
    ];

    [PostgresFact]
    public async Task Players_unlock_achievements_once_and_the_page_shows_rates_among_recent_players()
    {
        await using var people = await TeamPeople.CreateAsync();
        var maker = people.As("maker");
        var ada = people.As("player-1", "ada@example.com");
        var grace = people.As("player-2", "grace@example.com");
        var team = people.Accounts.Team("achievements", "maker");
        people.Accounts.Publish(team);
        Guid work, release;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await using (var db = people.Db())
        {
            work = await PlayableWorks.SeedAsync(db, team, WorkAudience.Public, change: says => says with { Achievements = Achievements });
            release = await db.WorkReleases.Select(r => r.Id).SingleAsync();
            // Three players this month and one long ago: the rates count the three.
            foreach (var (subject, day) in new[]
                     {
                         ("player-1", today), ("player-1", today.AddDays(-3)), ("player-2", today.AddDays(-29)),
                         ("player-3", today), ("player-4", today.AddDays(-30))
                     })
                db.WorkDayPlayers.Add(new WorkDayPlayerRecord
                {
                    WorkId = work, Day = day, SubjectHash = PlayStatsStore.SubjectHash(subject)
                });
            await db.SaveChangesAsync();
        }
        async Task<(DateTimeOffset At, bool New)> UnlockAsync(HttpClient client, string id, bool test = false)
        {
            var unlocked = await client.AskAsync(work, "achievements.unlock", new { id }, test ? release : null, test);
            Assert.Equal(id, unlocked.GetProperty("id").GetString());
            return (unlocked.GetProperty("unlockedAt").GetDateTimeOffset(), unlocked.GetProperty("new").GetBoolean());
        }
        async Task<string[]> HasAsync(HttpClient client, bool test = false) =>
            [.. (await client.AskAsync(work, "achievements.list", release: test ? release : null, test: test)).GetProperty("achievements")
                .EnumerateArray().Where(one => one.GetProperty("unlockedAt").ValueKind != JsonValueKind.Null)
                .Select(one => one.GetProperty("id").GetString()!)];

        // Of several windows at once, one unlocks it. All of them hear the time of the first.
        var unlocks = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => UnlockAsync(ada, "first_win")));
        Assert.Single(unlocks, one => one.New);
        Assert.Single(unlocks.Select(one => one.At).Distinct());
        Assert.Equal((unlocks[0].At, false), await UnlockAsync(ada, "first_win"));
        Assert.Equal("not-found", await ada.RefusedAsync(work, "achievements.unlock", new { id = "new_one" }));

        // A maker's test unlocks nothing for their play.
        Assert.True((await UnlockAsync(maker, "speedrun", test: true)).New);
        Assert.Equal((0, 1), ((await HasAsync(maker)).Length, (await HasAsync(maker, test: true)).Length));

        await UnlockAsync(grace, "first_win");
        await UnlockAsync(grace, "cellar");
        // A player who didn't play this month counts toward neither side of a rate.
        await UnlockAsync(people.As("player-4"), "speedrun");

        async Task<JsonElement> PageAsync(HttpClient client) =>
            await client.GetFromJsonAsync<JsonElement>($"/api/works/{work}/achievements");
        static string Counts(JsonElement page) => string.Join(' ', new[] { "total", "unlocked", "players", "windowDays", "hiddenLocked" }
            .Select(name => page.GetProperty(name).GetRawText()));
        static string[] Shown(JsonElement page) => [.. page.GetProperty("achievements").EnumerateArray().Select(one =>
            $"{one.GetProperty("id")} {one.GetProperty("rate")} {one.GetProperty("unlockedAt").ValueKind}")];
        var page = await PageAsync(ada);
        Assert.Equal("3 1 3 30 1", Counts(page));
        Assert.Equal(["first_win 0.6667 String", "speedrun 0 Null"], Shown(page));
        var first = page.GetProperty("achievements")[0];
        Assert.Equal(("First win", "Win a match."), (first.GetProperty("title").GetString(), first.GetProperty("description").GetString()));
        // A hidden one is only counted for everybody who doesn't have it.
        Assert.DoesNotContain("cellar", page.GetRawText());
        Assert.Equal(["first_win 0.6667 String", "speedrun 0 Null", "cellar 0.3333 String"], Shown(await PageAsync(grace)));
        Assert.Equal("3 null 3 30 1", Counts(await PageAsync(people.Anonymous())));
        Assert.Equal("3 0 3 30 1", Counts(await PageAsync(people.As("player-3"))));
        Assert.Equal(HttpStatusCode.NotFound, (await ada.GetAsync($"/api/works/{Guid.NewGuid()}/achievements")).StatusCode);

        // Deleting a player's data deletes their unlocks, and only theirs.
        var deleted = await grace.PostAsJsonAsync("/api/me/data/delete", new { confirm = "grace@example.com" });
        Assert.Equal(2, (await deleted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted")
            .GetProperty("achievements").GetInt32());
        Assert.Empty(await HasAsync(grace));
        Assert.Equal(["first_win"], await HasAsync(ada));
        await using (var db = people.Db())
        {
            await db.Works.Where(g => g.Id == work).ExecuteDeleteAsync();
            Assert.False(await db.WorkAchievementUnlocks.AnyAsync());
        }
    }

    [PostgresFact]
    public async Task Editors_see_how_many_unlocked_each_achievement()
    {
        await using var people = await TeamPeople.CreateAsync();
        var owner = people.As("owner-1", "owner@example.com");
        var team = people.Accounts.Team("achievements-team", "owner-1", ("viewer-1", WorkspaceRole.Viewer));
        people.Accounts.Publish(team);
        Guid work, release;
        await using (var db = people.Db())
        {
            work = await PlayableWorks.SeedAsync(db, team, WorkAudience.Team, change: says => says with { Achievements = Achievements });
            release = await db.WorkReleases.Select(r => r.Id).SingleAsync();
        }
        var studio = $"/api/workspaces/{team}/works/{work}/achievements";
        await owner.AskAsync(work, "achievements.unlock", new { id = "cellar" });
        await owner.AskAsync(work, "achievements.unlock", new { id = "speedrun" }, release, test: true);

        var listed = await owner.GetAsync(studio);
        Assert.Equal("no-store", listed.Headers.CacheControl?.ToString());
        Assert.Equal(["first_win First win False 0 0", "speedrun Speedrun False 0 1", "cellar The cellar True 1 0"],
            (await listed.Content.ReadFromJsonAsync<JsonElement[]>())!.Select(one => string.Join(' ',
                new[] { "id", "title", "hidden", "players", "testPlayers" }.Select(name => one.GetProperty(name).ToString()))));

        foreach (var client in new[] { people.As("viewer-1"), people.As("stranger-1") })
            await TeamPeople.AssertProblemAsync(await client.GetAsync(studio), HttpStatusCode.NotFound, "not-found");
        foreach (var elsewhere in new[]
                 {
                     studio.Replace($"{work}", $"{Guid.NewGuid()}"), studio.Replace(team, people.Accounts.Personal("owner-1"))
                 })
            await TeamPeople.AssertProblemAsync(await owner.GetAsync(elsewhere), HttpStatusCode.NotFound, "not-found");
    }

    [Theory]
    [InlineData(1, 0, null)]
    [InlineData(3, 2, 1.0)]
    [InlineData(1, 2, 0.5)]
    [InlineData(2, 3, 0.6667)]
    public void A_rate_is_never_above_one_and_there_is_none_without_players(int unlocks, int players, double? rate) =>
        Assert.Equal(rate, WorkAchievements.Rate(unlocks, players));
}
