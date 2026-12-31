using System.Net;
using System.Net.Http.Json;
using Ayrport.Application.Jams;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>A game jam from its announcement to its result.</summary>
public sealed class JamsPostgresTests
{
    private const string Operator = "operator";

    [PostgresFact]
    public async Task Only_operators_run_jams_and_the_theme_is_a_secret_until_the_start()
    {
        await using var people = await StartAsync();
        using var host = people.As(Operator);
        using var player = people.As("player");
        using var guest = people.Anonymous();

        Assert.Equal(HttpStatusCode.NotFound, (await player.PostAsJsonAsync("/api/jams", Dates(1, 2, 3))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.PostAsJsonAsync("/api/jams", Dates(1, 2, 3))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.PostAsJsonAsync("/api/jams", Dates(1, 3, 2))).StatusCode);
        using var created = await host.PostAsJsonAsync("/api/jams", Dates(1, 2, 3));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var jam = (await created.Content.ReadFromJsonAsync<JamView>())!;
        Assert.Equal(("Winter jam", "Only one light", JamPhases.Upcoming, 0), (jam.Title, jam.Theme, jam.Phase, jam.Entries));

        var listed = (await guest.GetFromJsonAsync<JamListView>("/api/jams"))!;
        Assert.False(listed.CanManage);
        Assert.Null(Assert.Single(listed.Items).Theme);
        Assert.Null((await PageAsync(player, jam.Id)).Jam.Theme);
        var head = $"/api/pages/jams/{jam.Id}";
        Assert.DoesNotContain("light", await guest.GetStringAsync(head));
        Assert.True((await host.GetFromJsonAsync<JamListView>("/api/jams"))!.CanManage);
        Assert.Equal("Only one light", (await PageAsync(host, jam.Id)).Jam.Theme);

        await MoveAsync(host, jam.Id, -1, 2, 3);
        Assert.Equal("Only one light", (await PageAsync(guest, jam.Id)).Jam.Theme);
        Assert.Contains("Theme: Only one light.", await guest.GetStringAsync(head));

        Assert.Equal(HttpStatusCode.NotFound, (await player.PutAsJsonAsync($"/api/jams/{jam.Id}", Dates(-1, 9, 10))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.DeleteAsync($"/api/jams/{jam.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.DeleteAsync($"/api/jams/{jam.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/jams/{jam.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(head)).StatusCode);
    }

    [PostgresFact]
    public async Task A_workspace_enters_one_public_game_that_it_made_during_the_jam()
    {
        await using var people = await StartAsync();
        using var host = people.As(Operator);
        using var editor = people.As("editor");
        using var viewer = people.As("viewer");
        var workspace = people.Accounts.Team("works", "editor", ("viewer", WorkspaceRole.Viewer));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var old = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Made last year");
        await db.Games.Where(g => g.Id == old).ExecuteUpdateAsync(s => s.SetProperty(g => g.CreatedAt, DateTimeOffset.UtcNow.AddYears(-1)));
        var team = await PlayableGames.SeedAsync(db, workspace, GameAudience.Team, title: "For the team");
        var first = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Lantern");
        var second = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Lighthouse");
        var jam = await CreateAsync(host, 1, 2, 3);

        await TeamPeople.AssertProblemAsync(await EnterAsync(editor, jam, first), HttpStatusCode.Conflict, "jam-phase");
        await MoveAsync(host, jam, -1, 2, 3);
        Assert.Equal([second, first], (await PageAsync(editor, jam)).Enterable.Select(g => g.Id));
        Assert.Empty((await PageAsync(viewer, jam)).Enterable);
        foreach (var id in new[] { old, team })
            await TeamPeople.AssertProblemAsync(await EnterAsync(editor, jam, id), HttpStatusCode.Conflict, "not-enterable");
        Assert.Equal(HttpStatusCode.NotFound, (await EnterAsync(viewer, jam, first)).StatusCode);

        foreach (var id in new[] { first, first, second })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await EnterAsync(editor, jam, id)).StatusCode);
            var entry = Assert.Single((await PageAsync(editor, jam)).Entries);
            Assert.Equal((id, true, false, null), (entry.Game.Id, entry.Mine, entry.Voted, entry.Votes));
        }
        Assert.Equal(1, Assert.Single((await viewer.GetFromJsonAsync<JamListView>("/api/jams"))!.Items).Entries);

        // What the catalog doesn't show isn't in the jam either, and comes back with it.
        await db.Games.Where(g => g.Id == second).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Empty((await PageAsync(editor, jam)).Entries);
        Assert.Equal(0, Assert.Single((await viewer.GetFromJsonAsync<JamListView>("/api/jams"))!.Items).Entries);
        await db.Games.Where(g => g.Id == second).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, (DateTimeOffset?)null));
        Assert.Single((await PageAsync(editor, jam)).Entries);
        await db.GameReleases.Where(r => r.GameId == second).ExecuteUpdateAsync(s => s.SetProperty(r => r.IsValidated, false));
        Assert.Empty((await PageAsync(editor, jam)).Entries);
        Assert.Equal(0, Assert.Single((await viewer.GetFromJsonAsync<JamListView>("/api/jams"))!.Items).Entries);
        Assert.DoesNotContain(second, (await PageAsync(editor, jam)).Enterable.Select(g => g.Id));

        Assert.Equal(HttpStatusCode.NotFound, (await viewer.DeleteAsync(Entry(jam, second))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await editor.DeleteAsync(Entry(jam, second))).StatusCode);
        Assert.Empty((await PageAsync(editor, jam)).Entries);
    }

    [PostgresFact]
    public async Task People_vote_for_three_games_of_others_and_see_the_result_when_the_voting_is_over()
    {
        await using var people = await StartAsync();
        using var host = people.As(Operator);
        using var voter = people.As("voter");
        using var guest = people.Anonymous();
        await using var db = people.Db();
        var jam = await CreateAsync(host, -1, 2, 3);
        var games = new List<Guid>();
        foreach (var name in new[] { "one", "two", "three", "four" })
        {
            var workspace = people.Accounts.Team(name, name);
            people.Accounts.Publish(workspace);
            games.Add(await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: name));
            using var maker = people.As(name);
            Assert.Equal(HttpStatusCode.NoContent, (await EnterAsync(maker, jam, games[^1])).StatusCode);
        }

        await TeamPeople.AssertProblemAsync(await VoteAsync(voter, jam, games[0]), HttpStatusCode.Conflict, "jam-phase");
        await MoveAsync(host, jam, -2, -1, 1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await VoteAsync(guest, jam, games[0])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await VoteAsync(voter, jam, Guid.NewGuid())).StatusCode);
        using (var maker = people.As("one"))
        {
            await TeamPeople.AssertProblemAsync(await VoteAsync(maker, jam, games[0]), HttpStatusCode.Conflict, "own-entry");
            Assert.Equal(HttpStatusCode.NoContent, (await VoteAsync(maker, jam, games[2])).StatusCode);
        }
        // An entry that isn't public any more isn't on the page, and takes no votes from those who can still open it.
        await db.Games.Where(g => g.Id == games[0]).ExecuteUpdateAsync(s => s.SetProperty(g => g.Audience, GameAudience.Unlisted));
        Assert.Equal(HttpStatusCode.NotFound, (await VoteAsync(voter, jam, games[0])).StatusCode);
        await db.Games.Where(g => g.Id == games[0]).ExecuteUpdateAsync(s => s.SetProperty(g => g.Audience, GameAudience.Public));
        foreach (var id in new[] { games[0], games[1], games[1], games[2] })
            Assert.Equal(HttpStatusCode.NoContent, (await VoteAsync(voter, jam, id)).StatusCode);
        await TeamPeople.AssertProblemAsync(await VoteAsync(voter, jam, games[3]), HttpStatusCode.Conflict, "no-votes-left");
        Assert.Equal(HttpStatusCode.NoContent, (await voter.DeleteAsync(Votes(jam, games[0]))).StatusCode);
        var page = await PageAsync(voter, jam);
        Assert.Equal(1, page.VotesLeft);
        Assert.Equal([games[1], games[2]], page.Entries.Where(e => e.Voted).Select(e => e.Game.Id).Order(Comparer<Guid>.Create(
            (a, b) => games.IndexOf(a) - games.IndexOf(b))));
        Assert.All(page.Entries, entry => Assert.Null(entry.Votes));
        Assert.Equal(page.Entries.Select(e => e.Game.Id), (await PageAsync(guest, jam)).Entries.Select(e => e.Game.Id));

        await MoveAsync(host, jam, -3, -2, -1);
        await TeamPeople.AssertProblemAsync(await VoteAsync(voter, jam, games[3]), HttpStatusCode.Conflict, "jam-phase");
        var result = (await PageAsync(guest, jam)).Entries;
        Assert.Equal([2, 1, 0, 0], result.Select(e => e.Votes!.Value));
        Assert.Equal([games[2], games[1]], result.Take(2).Select(e => e.Game.Id));

        // A deleted game leaves with its votes, and so do the votes of someone who deletes their player data.
        using (var maker = people.As("two"))
        {
            var workspace = (await db.Games.AsNoTracking().SingleAsync(g => g.Id == games[1])).WorkspaceId;
            var slug = (await db.Games.AsNoTracking().SingleAsync(g => g.Id == games[1])).Slug;
            (await maker.PostAsJsonAsync($"/api/workspaces/{workspace}/games/{games[1]}/delete", new { confirm = slug }))
                .EnsureSuccessStatusCode();
        }
        Assert.Equal([games[2]], await db.JamVotes.Where(v => v.Subject == "voter").Select(v => v.GameId).ToListAsync());
        Assert.Equal(3, await db.JamEntries.CountAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await host.DeleteAsync(Entry(jam, games[3]))).StatusCode);
        Assert.Equal(2, await db.JamEntries.CountAsync());
    }

    private static string Entry(Guid jam, Guid game) => $"/api/jams/{jam}/entries/{game}";
    private static string Votes(Guid jam, Guid game) => $"/api/jams/{jam}/votes/{game}";
    private static Task<HttpResponseMessage> EnterAsync(HttpClient client, Guid jam, Guid game) =>
        client.PutAsync(Entry(jam, game), null);
    private static Task<HttpResponseMessage> VoteAsync(HttpClient client, Guid jam, Guid game) =>
        client.PutAsync(Votes(jam, game), null);

    /// <summary>A jam whose three dates are this many days from now.</summary>
    private static object Dates(int starts, int ends, int votingEnds) => new
    {
        title = "Winter jam", theme = "Only one light", description = "Three days.",
        startsAt = DateTimeOffset.UtcNow.AddDays(starts), endsAt = DateTimeOffset.UtcNow.AddDays(ends),
        votingEndsAt = DateTimeOffset.UtcNow.AddDays(votingEnds)
    };

    private static async Task<Guid> CreateAsync(HttpClient host, int starts, int ends, int votingEnds) =>
        (await (await host.PostAsJsonAsync("/api/jams", Dates(starts, ends, votingEnds))).Content.ReadFromJsonAsync<JamView>())!.Id;

    private static async Task MoveAsync(HttpClient host, Guid jam, int starts, int ends, int votingEnds) =>
        (await host.PutAsJsonAsync($"/api/jams/{jam}", Dates(starts, ends, votingEnds))).EnsureSuccessStatusCode();

    private static async Task<JamPageView> PageAsync(HttpClient client, Guid jam) =>
        (await client.GetFromJsonAsync<JamPageView>($"/api/jams/{jam}"))!;

    private static Task<TeamPeople> StartAsync() =>
        TeamPeople.CreateAsync((connection, subject, claims) => new AyrportApiFactory(new()
        {
            ["ConnectionStrings:Database"] = connection, ["Operator:Subjects:0"] = Operator
        }, configure: builder => builder.UseTestSubject(subject, claims)));
}
