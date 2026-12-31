using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

public sealed class WorkCatalogTests
{
    [PostgresFact]
    public async Task Discovery_and_collections_share_current_access_and_never_confer_it()
    {
        await using var people = await TeamPeople.CreateAsync((connection, subject, claims) =>
            new AyrportApiFactory(new()
            {
                ["ConnectionStrings:Database"] = connection
            }, configure: builder => builder.UseTestSubject(subject, claims)));
        using var owner = people.As("curator");
        using var other = people.As("other");
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("works", "curator");
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var hidden = await PlayableGames.SeedAsync(db, workspace, GameAudience.Private, title: "Secret");
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Waves");
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Tides");
        db.GameReleases.Local.Single(r => r.GameId == id).ArtifactJson =
            new ArtifactProfile("read", ["poem"], [], [], []).ToJson();
        var tides = await db.Games.SingleAsync(g => g.Id == id);
        tides.Tags = ["shore"];
        tides.GoLive();
        await db.SaveChangesAsync();
        var list = $"/api/makers/{workspace}/works";
        var cards = (await guest.GetFromJsonAsync<JsonElement>(list)).GetProperty("items");
        Assert.Equal([id, game], cards.EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToArray());
        Assert.DoesNotContain("turns", cards.GetRawText());
        var poems = await guest.GetFromJsonAsync<JsonElement>(list + "?q=shore");
        Assert.Equal(1, poems.GetProperty("items").GetArrayLength());
        var category = await guest.GetFromJsonAsync<JsonElement>(list + "?category=poem");
        Assert.Equal(id, category.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.GetAsync(list + "?cursor=v1.games")).StatusCode);
        var collection = $"/api/collections/{Guid.NewGuid()}";
        var draft = new { title = "Coast", revision = 0, visibility = "private", coverId = id,
            items = new[] { new { id, note = "Retreating tide" }, new { id = game, note = "A wave" } } };
        (await owner.PutAsJsonAsync(collection, draft)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(collection)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(collection, draft)).StatusCode);
        (await owner.PutAsJsonAsync(collection, draft with { revision = 1, visibility = "unlisted" })).EnsureSuccessStatusCode();
        Assert.Empty((await guest.GetFromJsonAsync<JsonElement>("/api/collections")).GetProperty("items").EnumerateArray());
        Assert.Contains("Retreating tide", await guest.GetStringAsync(collection));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync($"/api/bookmarks/{hidden}", new {})).StatusCode);
        (await owner.PutAsJsonAsync($"/api/bookmarks/{id}", new {})).EnsureSuccessStatusCode();
        Assert.Contains("Tides", await owner.GetStringAsync("/api/bookmarks"));
        Assert.DoesNotContain("Tides", await other.GetStringAsync("/api/bookmarks"));
        await db.Games.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        var reduced = await guest.GetStringAsync(collection);
        Assert.DoesNotContain("Retreating tide", reduced);
        Assert.DoesNotContain(id.ToString(), reduced);
        Assert.DoesNotContain("Tides", await owner.GetStringAsync("/api/bookmarks"));
        var remaining = (await guest.GetFromJsonAsync<JsonElement>(list)).GetProperty("items");
        Assert.Equal(game, remaining.EnumerateArray().Single().GetProperty("id").GetGuid());
        (await owner.DeleteAsync(collection)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(collection)).StatusCode);
    }

    [PostgresFact]
    public async Task A_Team_finds_all_that_it_shares_in_one_list_and_nobody_else_does()
    {
        await using var people = await TeamPeople.CreateAsync((connection, subject, claims) =>
            new AyrportApiFactory(new()
            {
                ["ConnectionStrings:Database"] = connection
            }, configure: builder => builder.UseTestSubject(subject, claims)));
        using var viewer = people.As("viewer");
        using var stranger = people.As("stranger");
        using var guest = people.Anonymous();
        var team = people.Accounts.Team("art", "owner", ("viewer", WorkspaceRole.Viewer));
        var other = people.Accounts.Team("lab", "stranger");
        people.Accounts.Publish(team);
        people.Accounts.Publish(other);
        await using var db = people.Db();
        var game = await PlayableGames.SeedAsync(db, team, GameAudience.Team, title: "Waves");
        var story = await PlayableGames.SeedAsync(db, team, GameAudience.Team, title: "Winter", rating: new("mature", "Bereavement"));
        var poem = await PlayableGames.SeedAsync(db, team, GameAudience.Team, title: "Tides");
        db.GameReleases.Local.Single(r => r.GameId == poem).ArtifactJson =
            new ArtifactProfile("read", ["poem"], [], [], []).ToJson();
        var open = await PlayableGames.SeedAsync(db, team, GameAudience.Public, title: "Dawn");
        await PlayableGames.SeedAsync(db, team, GameAudience.Private, title: "Draft");
        await PlayableGames.SeedAsync(db, team, GameAudience.Team, published: false, title: "Offline");
        await PlayableGames.SeedAsync(db, other, GameAudience.Team, title: "Of another Team");
        var path = $"/api/workspaces/{team}/team-works";
        async Task<JsonElement[]> List(string query = "") =>
            (await viewer.GetFromJsonAsync<JsonElement>(path + query)).GetProperty("items").EnumerateArray().ToArray();
        async Task<Guid[]> Ids(string query) => (await List(query)).Select(c => c.GetProperty("id").GetGuid()).ToArray();

        var all = await List();
        Assert.Equivalent(new[] { game, story, poem }, all.Select(c => c.GetProperty("id").GetGuid()), strict: true);
        // A title with mature themes shows its name and its notes.
        var notice = all.Single(c => c.GetProperty("id").GetGuid() == story);
        Assert.Equal(("Winter", "", "Bereavement"), (notice.GetProperty("title").GetString(),
            notice.GetProperty("description").GetString(), notice.GetProperty("contentNotes").GetString()));
        Assert.Equal([poem], await Ids("?category=poem"));
        Assert.Equal([game], await Ids("?q=wav"));
        Assert.Empty(await Ids("?mobile=true"));
        await db.Games.Where(g => g.Id == game).ExecuteUpdateAsync(s => s.SetProperty(g => g.LiveMobileFriendly, true));
        Assert.Equal([game], await Ids("?mobile=true"));
        (await viewer.GetAsync($"/api/games/{poem}")).EnsureSuccessStatusCode();

        // No public list has them, and the Team's list is only for its members.
        foreach (var client in new[] { viewer, guest })
            Assert.Equal([open], (await client.GetFromJsonAsync<JsonElement>($"/api/makers/{team}/works")).GetProperty("items")
                .EnumerateArray().Select(c => c.GetProperty("id").GetGuid()));
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(path)).StatusCode);
    }

    [PostgresFact]
    public async Task A_makers_list_has_pages_with_the_newest_first()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var guest = people.Anonymous();
        var maker = people.Accounts.Team("studio", "curator");
        await using var db = people.Db();
        people.Accounts.Publish(maker);
        List<Guid> made = [];
        for (var i = 0; i < 26; i++) made.Add(await PlayableGames.SeedAsync(db, maker, GameAudience.Public));
        async Task<(Guid[] Ids, string? Next)> Fetch(string query)
        {
            var page = await guest.GetFromJsonAsync<JsonElement>($"/api/makers/{maker}/works{query}");
            return (page.GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToArray(),
                page.GetProperty("nextCursor").GetString());
        }

        var (first, next) = await Fetch("");
        Assert.Equal(24, first.Length);
        // The next page is of the list as it was, whatever was published since.
        await PlayableGames.SeedAsync(db, maker, GameAudience.Public);
        var (last, end) = await Fetch("?cursor=" + next);
        Assert.Equal((made.Order(), null), (first.Concat(last).Order(), end), (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item2 == b.Item2);
    }
}
