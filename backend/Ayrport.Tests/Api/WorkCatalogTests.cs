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
    [Fact]
    public void Defaults_are_legacy_and_invalid_catalogs_fail_closed()
    {
        Assert.Equal(["game", "story"], new CatalogOptions().EnabledKinds);
        Assert.False(new CatalogOptions().Discoverable("story", new StoryOptions()));
        Assert.Throws<InvalidOperationException>(() => new CatalogOptions([]));
        Assert.Throws<InvalidOperationException>(() => new CatalogOptions(["game", "game"]));
        Assert.Throws<InvalidOperationException>(() => new CatalogOptions(["video"]));
    }

    [PostgresFact]
    public async Task Discovery_and_collections_share_current_access_and_never_confer_it()
    {
        await using var people = await TeamPeople.CreateAsync((connection, subject, claims) =>
            new AyrportApiFactory(new()
            {
                ["ConnectionStrings:Database"] = connection, ["Catalog:EnabledKinds:0"] = "poem",
                ["Catalog:EnabledKinds:1"] = "game"
            }, configure: builder => builder.UseTestSubject(subject, claims)));
        using var owner = people.As("curator");
        using var other = people.As("other");
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("works", "curator");
        await using var db = people.Db();
        people.Accounts.Publish(workspace);
        var hidden = await PlayableGames.SeedAsync(db, workspace, GameAudience.Private, title: "Secret");
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Waves");
        var input = new EditionInput { Text = "The sea\n   turns.", Excerpt = "The sea" };
        var id = await PlayableGames.PoemAsync(db, workspace, GameAudience.Public, "Tides", input, "form:free-verse", "theme:nature");
        var tides = await db.Games.SingleAsync(g => g.Id == id);
        tides.Tags = ["shore"];
        tides.GoLive();
        await db.SaveChangesAsync();
        var cards = (await guest.GetFromJsonAsync<JsonElement>("/api/works")).GetProperty("items");
        Assert.Equal([id, game], cards.EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToArray());
        Assert.DoesNotContain("turns", cards.GetRawText());
        var poems = await guest.GetFromJsonAsync<JsonElement>("/api/works?q=shore&language=en");
        Assert.Equal(1, poems.GetProperty("items").GetArrayLength());
        foreach (var close in new[] { "tidse", "poetry" })
            Assert.Equal(id, (await guest.GetFromJsonAsync<JsonElement>($"/api/works?q={close}")).GetProperty("items")
                .EnumerateArray().Single().GetProperty("id").GetGuid());
        Assert.Equal("""{"form":"free-verse","theme":"nature"}""", cards[0].GetProperty("labels").GetRawText());
        foreach (var (labels, found) in new[]
                 {
                     ("label=form:free-verse&label=theme:nature", 1), ("label=form:sonnet&label=form:free-verse", 1),
                     ("label=form:sonnet", 0), ("label=rhyme:false&q=nature", 1)
                 })
            Assert.Equal(found, (await guest.GetFromJsonAsync<JsonElement>("/api/works?kind=poem&" + labels))
                .GetProperty("items").GetArrayLength());
        // A label belongs to a kind, and only the kind's own are known.
        foreach (var query in new[] { "label=form:sonnet", "kind=poem&label=genre:puzzle", "kind=poem&label=form:limerick" })
            await TeamPeople.AssertProblemAsync(await guest.GetAsync("/api/works?" + query), HttpStatusCode.BadRequest, "invalid-request");
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/api/works?kind=image")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.GetAsync("/api/works?cursor=v1.games")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.GetAsync("/api/works?sort=other")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.GetAsync("/api/works?sort=popular&cursor=v2.1.0")).StatusCode);
        var surprise = await guest.GetFromJsonAsync<JsonElement>("/api/works?sort=surprise&q=shore&language=en");
        Assert.Equal(id, surprise.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, surprise.GetProperty("nextCursor").ValueKind);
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
        Assert.DoesNotContain("Tides", await guest.GetStringAsync("/api/works"));
        foreach (var sort in new[] { "undiscovered", "popular", "surprise" })
        {
            var remaining = await guest.GetFromJsonAsync<JsonElement>("/api/works?sort=" + sort);
            Assert.Equal(game, remaining.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid());
        }
        (await owner.DeleteAsync(collection)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(collection)).StatusCode);
    }

    [PostgresFact]
    public async Task A_Team_finds_all_that_it_shares_in_one_list_and_nobody_else_does()
    {
        await using var people = await TeamPeople.CreateAsync((connection, subject, claims) =>
            new AyrportApiFactory(new()
            {
                ["ConnectionStrings:Database"] = connection, ["Stories:Reading"] = "true", ["Stories:Discovery"] = "true",
                ["Catalog:EnabledKinds:0"] = "game", ["Catalog:EnabledKinds:1"] = "story", ["Catalog:EnabledKinds:2"] = "poem"
            }, configure: builder => builder.UseTestSubject(subject, claims)));
        using var viewer = people.As("viewer");
        using var stranger = people.As("stranger");
        using var guest = people.Anonymous();
        var team = people.Accounts.Team("art", "owner", ("viewer", WorkspaceRole.Viewer));
        var other = people.Accounts.Team("lab", "stranger");
        people.Accounts.Publish(team);
        people.Accounts.Publish(other);
        await using var db = people.Db();
        var text = new EditionInput { Text = "The sea", Excerpt = "The sea" };
        var game = await PlayableGames.SeedAsync(db, team, GameAudience.Team, title: "Waves");
        var story = await PlayableGames.SeedAsync(db, team, GameAudience.Team, title: "Winter",
            story: new WorkMetadata { Author = "B", Language = "en", Minutes = 4 }, rating: new("mature", "Bereavement"));
        var poem = await PlayableGames.PoemAsync(db, team, GameAudience.Team, "Tides", text);
        var open = await PlayableGames.PoemAsync(db, team, GameAudience.Public, "Dawn", text);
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
        Assert.Equal([poem], await Ids("?kind=poem"));
        Assert.Equal([game], await Ids("?q=wav"));
        Assert.Empty(await Ids("?mobile=true"));
        await db.Games.Where(g => g.Id == game).ExecuteUpdateAsync(s => s.SetProperty(g => g.LiveMobileFriendly, true));
        Assert.Equal([game], await Ids("?mobile=true"));
        (await viewer.GetAsync($"/api/works/{poem}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync(path + "?kind=image")).StatusCode);

        // No public list has them, and the Team's list is only for its members.
        foreach (var client in new[] { viewer, guest })
            Assert.Equal([open], (await client.GetFromJsonAsync<JsonElement>("/api/works")).GetProperty("items")
                .EnumerateArray().Select(c => c.GetProperty("id").GetGuid()));
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await guest.GetAsync(path)).StatusCode);
    }

    [PostgresFact]
    public async Task Discovery_rotates_publishers_and_only_counts_public_selections()
    {
        await using var people = await TeamPeople.CreateAsync((connection, subject, claims) =>
            new AyrportApiFactory(new() { ["ConnectionStrings:Database"] = connection },
                configure: builder => builder.UseTestSubject(subject, claims)));
        using var owner = people.As("curator");
        using var guest = people.Anonymous();
        var publisher = people.Accounts.Team("studio", "curator");
        using var author = people.As("independent");
        var other = people.Accounts.Team("independent", "independent");
        await using var db = people.Db();
        people.Accounts.Publish(publisher);
        people.Accounts.Publish(other);
        var favorite = await PlayableGames.SeedAsync(db, publisher, GameAudience.Public);
        var second = await PlayableGames.SeedAsync(db, other, GameAudience.Public);
        for (var i = 0; i < 24; i++) await PlayableGames.SeedAsync(db, publisher, GameAudience.Public);

        async Task<(Guid[] Ids, string? Next)> Fetch(string sort)
        {
            var result = await guest.GetFromJsonAsync<JsonElement>("/api/works?kind=game&sort=" + sort);
            return (result.GetProperty("items").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToArray(),
                result.GetProperty("nextCursor").GetString());
        }
        var collection = $"/api/collections/{Guid.NewGuid()}";
        var draft = new { title = "Shore", revision = 0, visibility = "unlisted", items = new[] { new { id = favorite } } };
        (await owner.PutAsJsonAsync(collection, draft)).EnsureSuccessStatusCode();
        Assert.DoesNotContain(favorite, (await Fetch("popular")).Ids);
        (await owner.PutAsJsonAsync(collection, draft with { revision = 1, visibility = "public" })).EnsureSuccessStatusCode();
        Assert.Equal(favorite, (await Fetch("popular")).Ids.First());
        var (first, next) = await Fetch("undiscovered");
        Assert.Equal(24, first.Length);
        Assert.Contains(second, first.Take(2));
        Assert.DoesNotContain(favorite, first);
        Assert.NotNull(next);
        var (last, end) = await Fetch("undiscovered&cursor=" + next);
        Assert.Null(end);
        Assert.Equal(26, first.Concat(last).Distinct().Count());
        Assert.Equal(favorite, last.Last());
        Assert.Equal(last, (await Fetch("undiscovered&cursor=" + next)).Ids);
    }
}
