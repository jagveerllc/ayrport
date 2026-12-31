using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.WorkServices;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

/// <summary>
/// Achievements (docs/game-services.md, "Achievements"), against PostgreSQL: unlocked once per player through the work
/// services, with separate unlocks in preview. Player data deletion also erases unlocks.
/// </summary>
public sealed class AchievementsPostgresTests
{
    private static readonly IReadOnlyList<Achievement> Live =
    [
        new("first_win", "First win", "Win a match.", false),
        new("speedrun", "Speedrun", null, false),
        new("cellar", "The cellar", "Find it.", true)
    ];

    private static Task<TeamPeople> PeopleAsync() => TeamPeople.CreateAsync((connection, subject, claims) =>
        new AyrportApiFactory(new() { ["ConnectionStrings:Database"] = connection },
            configure: builder => builder.UseTestSubject(subject, claims)));

    private static async Task<JsonElement> CallAsync(HttpClient client, Guid work, string method, object payload,
        bool preview = false)
    {
        var response = await client.PostAsJsonAsync($"/api/works/{work}/services{(preview ? "?preview=true" : "")}",
            new { method, payload });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<HttpResponseMessage> UnlockAsync(HttpClient client, Guid work, object payload) =>
        client.PostAsJsonAsync($"/api/works/{work}/services", new { method = "unlockAchievement", payload });

    [PostgresFact]
    public async Task Players_unlock_achievements_once_and_the_work_page_shows_rates_among_recent_players()
    {
        await using var people = await PeopleAsync();
        var publisher = people.As("pub-1", "pub@example.com");
        var ada = people.As("player-1", "ada@example.com");
        var grace = people.As("player-2", "grace@example.com");
        var lin = people.As("player-3", "lin@example.com");
        var workspace = await PlayableWorks.PersonalAsync(publisher);
        Guid work;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await using (var db = people.Db())
        {
            people.Accounts.Publish(workspace);
            work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
            await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(set => set
                .SetProperty(g => g.AchievementsJson, WorkAchievements.Serialize(Live))
                .SetProperty(g => g.LiveAchievementsJson, WorkAchievements.Serialize(Live)));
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

        // An unlock happens once; later calls answer the first.
        var first = await CallAsync(ada, work, "unlockAchievement", new { achievement = "first_win" });
        Assert.Equal(("first_win", "First win", true), (first.GetProperty("id").GetString(),
            first.GetProperty("name").GetString(), first.GetProperty("newlyUnlocked").GetBoolean()));
        var again = await CallAsync(ada, work, "unlockAchievement", new { achievement = "first_win" });
        Assert.False(again.GetProperty("newlyUnlocked").GetBoolean());
        Assert.Equal(first.GetProperty("unlockedAt").GetDateTimeOffset(), again.GetProperty("unlockedAt")
            .GetDateTimeOffset());

        // Unknown achievements and invalid input are refused.
        await TeamPeople.AssertProblemAsync(await UnlockAsync(ada, work, new { achievement = "new_one" }),
            HttpStatusCode.NotFound, "unknown-achievement");
        await TeamPeople.AssertProblemAsync(await UnlockAsync(ada, work, new { achievement = "has space" }),
            HttpStatusCode.BadRequest, "invalid-achievement");
        await TeamPeople.AssertProblemAsync(await UnlockAsync(ada, work, new { achievement = new string('a', 33) }),
            HttpStatusCode.BadRequest, "invalid-request");
        await TeamPeople.AssertProblemAsync(await UnlockAsync(ada, work, new { achievement = "first_win", subject = "x" }),
            HttpStatusCode.BadRequest, "invalid-request");

        var list = await CallAsync(ada, work, "listAchievements", new { });
        Assert.Equal((1, 3), (list.GetProperty("unlocked").GetInt32(), list.GetProperty("total").GetInt32()));
        Assert.Equal(["first_win", "speedrun", "cellar"],
            list.GetProperty("achievements").EnumerateArray().Select(a => a.GetProperty("id").GetString()));
        var cellar = list.GetProperty("achievements")[2];
        Assert.Equal((true, false, JsonValueKind.Null), (cellar.GetProperty("hidden").GetBoolean(),
            cellar.GetProperty("unlocked").GetBoolean(), cellar.GetProperty("unlockedAt").ValueKind));

        // Preview unlocks stay separate even though the achievement definitions are shared.
        var preview = await CallAsync(publisher, work, "unlockAchievement", new { achievement = "speedrun" }, true);
        Assert.True(preview.GetProperty("newlyUnlocked").GetBoolean());
        Assert.Equal(0, (await CallAsync(publisher, work, "listAchievements", new { })).GetProperty("unlocked")
            .GetInt32());
        Assert.Equal(1, (await CallAsync(publisher, work, "listAchievements", new { }, true)).GetProperty("unlocked")
            .GetInt32());

        await CallAsync(grace, work, "unlockAchievement", new { achievement = "first_win" });
        await CallAsync(grace, work, "unlockAchievement", new { achievement = "cellar" });
        // A player who didn't play this month counts toward neither side of a rate.
        await CallAsync(people.As("player-4"), work, "unlockAchievement", new { achievement = "speedrun" });

        var page = await ada.GetFromJsonAsync<JsonElement>($"/api/works/{work}/achievements");
        Assert.Equal((3, 1, 3, 30, 1), (page.GetProperty("total").GetInt32(), page.GetProperty("unlocked").GetInt32(),
            page.GetProperty("players").GetInt32(), page.GetProperty("windowDays").GetInt32(),
            page.GetProperty("hiddenLocked").GetInt32()));
        var shown = page.GetProperty("achievements").EnumerateArray().ToDictionary(a => a.GetProperty("id").GetString()!);
        Assert.Equal(["first_win", "speedrun"], shown.Keys);
        Assert.Equal(0.6667, shown["first_win"].GetProperty("rate").GetDouble());
        Assert.Equal(0, shown["speedrun"].GetProperty("rate").GetDouble());
        Assert.Equal(JsonValueKind.String, shown["first_win"].GetProperty("unlockedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, shown["speedrun"].GetProperty("unlockedAt").ValueKind);

        // A hidden achievement is on the page only for a player who has it.
        var gracePage = await grace.GetFromJsonAsync<JsonElement>($"/api/works/{work}/achievements");
        Assert.Equal(0, gracePage.GetProperty("hiddenLocked").GetInt32());
        var graceCellar = gracePage.GetProperty("achievements").EnumerateArray()
            .Single(a => a.GetProperty("id").GetString() == "cellar");
        Assert.Equal((true, 0.3333), (graceCellar.GetProperty("hidden").GetBoolean(),
            graceCellar.GetProperty("rate").GetDouble()));
        var guest = await people.Anonymous().GetFromJsonAsync<JsonElement>($"/api/works/{work}/achievements");
        Assert.Equal(JsonValueKind.Null, guest.GetProperty("unlocked").ValueKind);
        Assert.Equal(1, guest.GetProperty("hiddenLocked").GetInt32());
        var linPage = await lin.GetFromJsonAsync<JsonElement>($"/api/works/{work}/achievements");
        Assert.Equal(0, linPage.GetProperty("unlocked").GetInt32());

        // A work nobody may see has no achievements page.
        Assert.Equal(HttpStatusCode.NotFound, (await ada.GetAsync($"/api/works/{Guid.NewGuid()}/achievements"))
            .StatusCode);

        // Deleting a player's data deletes their unlocks, and only theirs.
        var deleted = await grace.PostAsJsonAsync("/api/me/data/delete", new { confirm = "grace@example.com" });
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(2, (await deleted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("deleted")
            .GetProperty("achievements").GetInt32());
        await using (var db = people.Db())
        {
            Assert.False(await db.WorkAchievementUnlocks.AnyAsync(u =>
                u.SubjectHash == PlayStatsStore.SubjectHash("player-2")));
            Assert.Equal(1, await db.WorkAchievementUnlocks.CountAsync(u =>
                u.SubjectHash == PlayStatsStore.SubjectHash("player-1")));
            // Deleting the work deletes every unlock of it.
            await db.Works.Where(g => g.Id == work).ExecuteDeleteAsync();
            Assert.False(await db.WorkAchievementUnlocks.AnyAsync());
        }
    }

    [PostgresFact]
    public async Task Editors_set_achievements_in_the_studio_and_a_work_outside_the_catalog_gets_them_at_once()
    {
        await using var people = await TeamPeople.CreateAsync();
        var owner = people.As("owner-1", "owner@example.com");
        var viewer = people.As("viewer-1", "viewer@example.com");
        var stranger = people.As("stranger-1", "stranger@example.com");
        var team = people.Accounts.Team("achievements-team", "owner-1");
        people.Accounts.Join(team, "viewer-1", WorkspaceRole.Viewer);
        Guid work;
        await using (var db = people.Db())
        {
            people.Accounts.Publish(team);
            work = await PlayableWorks.SeedAsync(db, team, WorkAudience.Team);
        }
        var studio = $"/api/workspaces/{team}/works/{work}/achievements";

        var empty = await owner.GetAsync(studio);
        Assert.Equal("no-store", empty.Headers.CacheControl?.ToString());
        var none = await empty.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(none.GetProperty("achievements").EnumerateArray());

        var saved = await owner.PutAsJsonAsync(studio, new
        {
            achievements = new object[]
            {
                new { id = "first_win", name = " First win ", description = "Win a match." },
                new { id = "cellar", name = "The cellar", hidden = true }
            }
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var view = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["first_win", "cellar"],
            view.GetProperty("achievements").EnumerateArray().Select(a => a.GetProperty("id").GetString()));
        Assert.Equal(("First win", JsonValueKind.Null, true), (view.GetProperty("achievements")[0].GetProperty("name")
            .GetString(), view.GetProperty("achievements")[1].GetProperty("description").ValueKind,
            view.GetProperty("achievements")[1].GetProperty("hidden").GetBoolean()));
        await using (var db = people.Db())
        {
            var row = await db.Works.AsNoTracking().SingleAsync(g => g.Id == work);
            Assert.Equal((2, true), (row.MetadataRevision, row.IsPublished));
            Assert.Equal(row.AchievementsJson, row.LiveAchievementsJson);
        }
        var unlocked = await CallAsync(owner, work, "unlockAchievement", new { achievement = "cellar" });
        Assert.True(unlocked.GetProperty("newlyUnlocked").GetBoolean());
        var counted = await owner.GetFromJsonAsync<JsonElement>(studio);
        Assert.Equal((0, 1), (counted.GetProperty("achievements")[0].GetProperty("players").GetInt32(),
            counted.GetProperty("achievements")[1].GetProperty("players").GetInt32()));

        // Saving the same list again changes nothing.
        Assert.True((await owner.PutAsJsonAsync(studio, new
        {
            achievements = new object[]
            {
                new { id = "first_win", name = "First win", description = "Win a match.", hidden = false },
                new { id = "cellar", name = "The cellar", hidden = true }
            }
        })).IsSuccessStatusCode);
        await using (var db = people.Db())
            Assert.Equal(2, await db.Works.Where(g => g.Id == work).Select(g => g.MetadataRevision).SingleAsync());

        foreach (var body in new object[]
                 {
                     new { }, new { achievements = new object[] { new { id = "a b", name = "A" } } },
                     new { achievements = new object[] { new { id = "a", name = "A\nB" } } },
                     new { achievements = new object[] { new { id = "a", name = "A" }, new { id = "a", name = "B" } } },
                     new { achievements = new object?[] { null } }
                 })
            await TeamPeople.AssertProblemAsync(await owner.PutAsJsonAsync(studio, body), HttpStatusCode.BadRequest,
                "invalid-request");

        // Viewers read nothing here and change nothing; strangers find nothing.
        await TeamPeople.AssertProblemAsync(await viewer.GetAsync(studio), HttpStatusCode.NotFound, "not-found");
        await TeamPeople.AssertProblemAsync(await viewer.PutAsJsonAsync(studio, new { achievements = Array.Empty<object>() }),
            HttpStatusCode.Forbidden, "publisher-role-required");
        await TeamPeople.AssertProblemAsync(await stranger.GetAsync(studio), HttpStatusCode.NotFound, "not-found");
        await TeamPeople.AssertProblemAsync(await stranger.PutAsJsonAsync(studio, new { achievements = Array.Empty<object>() }),
            HttpStatusCode.NotFound, "not-found");
        await TeamPeople.AssertProblemAsync(await owner.GetAsync($"/api/workspaces/{team}/works/{Guid.NewGuid()}/achievements"),
            HttpStatusCode.NotFound, "not-found");

        // An empty list removes them all.
        var cleared = await (await owner.PutAsJsonAsync(studio, new { achievements = Array.Empty<object>() })).Content
            .ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, cleared.GetProperty("achievements").GetArrayLength());
        await using (var db = people.Db())
            Assert.Null(await db.Works.Where(g => g.Id == work).Select(g => g.AchievementsJson).SingleAsync());

        // A moderation hold freezes them.
        await using (var db = people.Db())
            await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        await TeamPeople.AssertProblemAsync(await owner.PutAsJsonAsync(studio, new
        {
            achievements = new object[] { new { id = "first_win", name = "First win" } }
        }), HttpStatusCode.Conflict, "title-hidden");
        await using (var db = people.Db())
        {
            Assert.Null(await db.Works.Where(g => g.Id == work).Select(g => g.AchievementsJson).SingleAsync());
            await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, (DateTimeOffset?)null));
        }

        // Without a publishing right nothing changes.
        people.Accounts.Publish(team, DateTimeOffset.UtcNow.AddMinutes(-1));
        await TeamPeople.AssertProblemAsync(await owner.PutAsJsonAsync(studio, new { achievements = Array.Empty<object>() }),
            HttpStatusCode.PaymentRequired, "publishing-plan-required");
    }

    [Fact]
    public void Achievements_are_checked_and_cleaned_as_stored()
    {
        var list = WorkAchievements.Normalize([
            new AchievementInput("first_win", "  First  win ", " Win. ", null),
            new AchievementInput("b", "B 🚀", "  ", true)
        ]);
        Assert.Equal([new Achievement("first_win", "First win", "Win.", false), new Achievement("b", "B 🚀", null, true)],
            list);
        Assert.Equal(list, WorkAchievements.Parse(WorkAchievements.Serialize(list!)));
        Assert.Empty(WorkAchievements.Parse(null));
        foreach (var bad in new AchievementInput?[][]
                 {
                     [new("a b", "A", null, null)], [new("", "A", null, null)], [new(new string('a', 33), "A", null, null)],
                     [new("a", "", null, null)], [new("a", new string('x', 61), null, null)],
                     [new("a", "A", new string('x', 201), null)], [new("a", "A\nB", null, null)],
                     [new("a", "A", null, null), new("a", "B", null, null)], [null]
                 })
            Assert.Null(WorkAchievements.Normalize(bad));
        Assert.Null(WorkAchievements.Normalize(Enumerable.Range(0, 101)
            .Select(i => (AchievementInput?)new AchievementInput($"a{i}", "A", null, null)).ToList()));
        Assert.Equal(100, WorkAchievements.Normalize(Enumerable.Range(0, 100)
            .Select(i => (AchievementInput?)new AchievementInput($"a{i}", "A", null, null)).ToList())!.Count);
        Assert.Equal(((double?)null, (double?)1.0, (double?)0.5), (WorkAchievements.Rate(1, 0), WorkAchievements.Rate(3, 2),
            WorkAchievements.Rate(1, 2)));
    }
}
