using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Application.WorkServices;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

/// <summary>
/// The player's name against PostgreSQL: a title gets it only from somebody who said yes to that title, and so do its boards. A yes can
/// be taken back, and is erased with the player's data.
/// </summary>
public sealed class PlayerNamesPostgresTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly WorkBoard Lap = new("lap", "Fastest lap", "lowest", "time", 0);

    [PostgresFact]
    public async Task A_yes_is_for_one_title_and_can_be_taken_back()
    {
        await using var people = await TeamPeople.CreateAsync();
        var player = people.As("player-1", "player@example.com");
        var team = people.Accounts.Team("names", "maker");
        people.Accounts.Publish(team);
        Guid asks, asksToo, ranks, never, hidden;
        await using (var db = people.Db())
        {
            Task<Guid> Seed(Func<WorkContents, WorkContents> change, WorkAudience audience = WorkAudience.Public) =>
                PlayableWorks.SeedAsync(db, team, audience, change: change);
            asks = await Seed(says => says with { Uses = ["person"] });
            asksToo = await Seed(says => says with { Requires = ["person"] });
            ranks = await Seed(says => says with { Boards = [Lap] });
            never = await Seed(says => says with { Uses = ["saves"] });
            hidden = await Seed(says => says with { Uses = ["person"] }, WorkAudience.Private);
        }
        async Task<bool?> ChoiceAsync(Guid work, HttpClient? client = null) => (await (client ?? player)
            .GetFromJsonAsync<JsonElement>($"/api/works/{work}")).GetProperty("showsName").Deserialize<bool?>();
        async Task<string?> NameAsync(Guid work) => (await player.AskAsync(work, "person.get")).GetProperty("name").GetString();
        async Task SetAsync(Guid work, bool shown)
        {
            var set = await player.PutAsJsonAsync($"/api/works/{work}/name", new { shown });
            Assert.True(set.IsSuccessStatusCode, await set.Content.ReadAsStringAsync());
            Assert.Equal(shown, (await set.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("shown").GetBoolean());
        }

        // Nobody was asked yet, and there is nothing to ask for a title that has no use for a name, or for a visitor.
        foreach (var work in new[] { asks, asksToo, ranks, never }) Assert.Null(await ChoiceAsync(work));
        Assert.Null(await NameAsync(asks));

        // A no is an answer too.
        await SetAsync(asks, false);
        Assert.False(await ChoiceAsync(asks));
        Assert.Null(await NameAsync(asks));
        var handle = people.Accounts.Handle("player-1");
        for (var twice = 0; twice < 2; twice++) await SetAsync(asks, true);
        Assert.Equal((true, handle), (await ChoiceAsync(asks), await NameAsync(asks)));
        // It says nothing about another title or another person.
        Assert.Equal((null, null), (await ChoiceAsync(asksToo), await NameAsync(asksToo)));
        Assert.Null(await ChoiceAsync(asks, people.As("player-2")));
        Assert.Null(await ChoiceAsync(asks, people.Anonymous()));

        foreach (var (client, work, body, status, code) in new (HttpClient, Guid, object, HttpStatusCode, string)[]
                 {
                     (player, asks, new { }, HttpStatusCode.BadRequest, "invalid-request"),
                     (player, hidden, new { shown = true }, HttpStatusCode.NotFound, "not-found"),
                     (player, Guid.NewGuid(), new { shown = true }, HttpStatusCode.NotFound, "not-found")
                 })
            await TeamPeople.AssertProblemAsync(await client.PutAsJsonAsync($"/api/works/{work}/name", body), status, code);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await people.Anonymous().PutAsJsonAsync($"/api/works/{asks}/name", new { shown = true })).StatusCode);

        // A moderator's decision takes the name away. The person can still say no.
        await SetAsync(ranks, true);
        await using (var db = people.Db())
        {
            await db.HideAsync(people.Accounts.Personal("player-1"));
            Assert.Null(await NameAsync(asks));
            await TeamPeople.AssertProblemAsync(await player.PutAsJsonAsync($"/api/works/{asksToo}/name", new { shown = true }),
                HttpStatusCode.Forbidden, "profile-hidden");
            await SetAsync(asksToo, false);
            await db.HideAsync(people.Accounts.Personal("player-1"), hidden: false);
        }
        Assert.Equal(handle, await NameAsync(asks));

        // Every yes at once. The titles stay asked, so none of them asks again.
        for (var twice = 0; twice < 2; twice++)
            Assert.Equal(HttpStatusCode.NoContent, (await player.DeleteAsync("/api/me/names")).StatusCode);
        foreach (var work in new[] { asks, asksToo, ranks }) Assert.False(await ChoiceAsync(work));
        Assert.Null(await NameAsync(asks));
    }

    [PostgresFact]
    public async Task Names_reach_the_scores_of_their_title_and_go_with_the_players_data()
    {
        await using var people = await TeamPeople.CreateAsync();
        var player = people.As("player-1", "player@example.com");
        var other = people.As("player-2");
        var team = people.Accounts.Team("names", "maker");
        people.Accounts.Publish(team);
        Guid work, second;
        await using (var db = people.Db())
        {
            work = await PlayableWorks.SeedAsync(db, team, WorkAudience.Public, change: says => says with { Boards = [Lap] });
            second = await PlayableWorks.SeedAsync(db, team, WorkAudience.Public, change: says => says with { Boards = [Lap] });
            var scores = new WorkScoreStore(db, new WorkNameStore(db, db.People()));
            for (var n = 1; n <= 12; n++)
                await scores.SubmitAsync(new WorkServiceCaller(work, $"player-{n}", false), Lap, n is 3 or 4 ? 3_000 : n * 1_000,
                    T0.AddSeconds(n));
            await scores.SubmitAsync(new WorkServiceCaller(second, "player-1", false), Lap, 5, T0);
        }
        foreach (var client in new[] { player, people.As("player-3") })
            Assert.True((await client.PutAsJsonAsync($"/api/works/{work}/name", new { shown = true })).IsSuccessStatusCode);
        var (ada, grace) = (people.Accounts.Handle("player-1"), people.Accounts.Handle("player-3"));

        // The title's page: the ten best, without a name for whoever didn't agree, and the caller's own marked.
        async Task<JsonElement[]> PageAsync(Guid title) => [.. (await player.GetFromJsonAsync<JsonElement>($"/api/works/{title}/scores"))[0]
            .GetProperty("top").EnumerateArray()];
        var lap = await PageAsync(work);
        Assert.Equal([1, 2, 3, 3, 5, 6, 7, 8, 9, 10], lap.Select(e => e.GetProperty("rank").GetInt32()));
        Assert.Equal([1_000L, 2_000, 3_000, 3_000, 5_000], lap.Take(5).Select(e => e.GetProperty("score").GetInt64()));
        Assert.Equal([ada, null, grace, null], lap.Take(4).Select(Handle));
        Assert.Equal([true, false, false], lap.Take(3).Select(e => e.GetProperty("mine").GetBoolean()));
        Assert.All(lap, e => Assert.Equal(["mine", "player", "rank", "score"], e.EnumerateObject().Select(m => m.Name).Order()));
        Assert.Null(Handle(Assert.Single(await PageAsync(second))));

        // The work gets the same names and nothing else about anybody, and nobody reads one of a person they blocked.
        async Task<string> TopAsync() => string.Join(' ', (await other.AskAsync(work, "scores.top", new { board = "lap" }))
            .GetProperty("entries").EnumerateArray().Take(3).Select(e => e.GetRawText()));
        Assert.Equal($$"""{"name":"{{ada}}","score":1000,"rank":1,"me":false} {"name":null,"score":2000,"rank":2,"me":true} """ +
            $$"""{"name":"{{grace}}","score":3000,"rank":3,"me":false}""", await TopAsync());
        await using (var db = people.Db())
            await db.RelateAsync(people.Accounts.Personal("player-2"), RelationKinds.Block, people.Accounts.Personal("player-1"));
        Assert.DoesNotContain(ada, await TopAsync());

        // On a title that only some people know of, a name leads nowhere: its page would tell others.
        await using (var db = people.Db())
            await db.Works.ExecuteUpdateAsync(set => set.SetProperty(g => g.Audience, WorkAudience.Unlisted));
        var unlisted = (await PageAsync(work))[0].GetProperty("player");
        Assert.Equal((null, "@" + ada), (unlisted.GetProperty("handle").GetString(), unlisted.GetProperty("name").GetString()));

        var erased = await player.PostAsJsonAsync("/api/me/data/delete", new { confirm = "player@example.com" });
        Assert.Equal(HttpStatusCode.OK, erased.StatusCode);
        await using (var db = people.Db())
            Assert.Equal(["player-3"], await db.WorkNames.Select(n => n.Subject).ToListAsync());
    }

    private static string? Handle(JsonElement entry) => entry.GetProperty("player") is { ValueKind: JsonValueKind.Object } player
        ? player.GetProperty("handle").GetString() : null;
}
