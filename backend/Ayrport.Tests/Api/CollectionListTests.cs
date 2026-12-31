using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>Finding collections among many, and saving the ones to come back to.</summary>
public sealed class CollectionListTests
{
    [Theory]
    [InlineData("#e5162b", "red")]
    [InlineData("#7a1f2b", "red")]
    [InlineData("#f28c28", "orange")]
    [InlineData("#6b4226", "orange")]
    [InlineData("#f5d547", "yellow")]
    [InlineData("#2e7d32", "green")]
    [InlineData("#0e7c7b", "teal")]
    [InlineData("#1b3a8c", "blue")]
    [InlineData("#87ceeb", "blue")]
    [InlineData("#6a3fa0", "purple")]
    [InlineData("#ff69b4", "pink")]
    [InlineData("#000000", "gray")]
    [InlineData("#f4f4f2", "gray")]
    [InlineData("", null)]
    public void A_color_belongs_to_the_name_that_people_use_for_it(string color, string? family) =>
        Assert.Equal(family, ColorFamilies.Of(color));

    private static Task<TeamPeople> StartAsync() => TeamPeople.CreateAsync((connection, subject, claims) =>
        new AyrportApiFactory(new()
        {
            ["ConnectionStrings:Database"] = connection, ["Catalog:EnabledKinds:0"] = "game"
        }, configure: builder => builder.UseTestSubject(subject, claims)));

    private static async Task<Guid> SaveAsync(HttpClient owner, string title, Guid[] works, string visibility = "public",
        string? color = null, string introduction = "", Guid? coverId = null)
    {
        var id = Guid.NewGuid();
        using var saved = await owner.PutAsJsonAsync($"/api/collections/{id}",
            new { title, introduction, visibility, color, coverId, revision = 0, items = works.Select(work => new { id = work }) });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        return id;
    }

    private static async Task<JsonElement> ReadAsync(HttpClient client, string query = "") =>
        await client.GetFromJsonAsync<JsonElement>("/api/collections" + query);

    private static Guid[] Ids(JsonElement cards) =>
        [.. (cards.ValueKind == JsonValueKind.Array ? cards : cards.GetProperty("items")).EnumerateArray().Select(c => c.GetProperty("id").GetGuid())];

    [PostgresFact]
    public async Task A_search_finds_collections_by_words_kind_color_and_whose_they_are()
    {
        await using var people = await StartAsync();
        using var ada = people.As("ada");
        using var bea = people.As("bea");
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("works", "ada");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var waves = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Waves");
        var picture = await PlayableGames.PictureAsync(db, waves);
        await db.Games.Where(g => g.Id == waves).ExecuteUpdateAsync(set => set.SetProperty(g => g.LiveColor, "#123456"));
        var maze = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Maze");
        var small = await PlayableGames.PictureAsync(db, maze);
        db.GameMediaRenditions.Add(new() { MediaId = small, Name = "thumb", Width = 480, Height = 270, Bytes = 60, Sha256 = new string('e', 64) });
        await db.SaveChangesAsync();
        var tides = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Tides",
            profile: new("read", ["poem"], [], [], []));

        var coast = await SaveAsync(ada, "Coast", [tides, waves, maze], color: "#1B3A8C", introduction: "Salt and wind");
        var puzzles = await SaveAsync(ada, "Puzzles 100%", [maze], color: "#e5162b", coverId: maze);
        var poems = await SaveAsync(bea, "Quiet lines", [tides]);
        var own = await SaveAsync(ada, "Drafts", [waves], "private", "#e5162b");
        var link = await SaveAsync(ada, "By link", [waves], "unlisted");

        var all = await ReadAsync(guest);
        Assert.Equal([poems, puzzles, coast], Ids(all));
        Assert.Equal((3, JsonValueKind.Null), (all.GetProperty("total").GetInt32(), all.GetProperty("nextCursor").ValueKind));
        Assert.Equal(["red", "blue"], all.GetProperty("colors").EnumerateArray().Select(c => c.GetString()));
        var card = all.GetProperty("items")[2];
        Assert.Equal(("#1b3a8c", 3, false), (card.GetProperty("color").GetString(), card.GetProperty("works").GetInt32(),
            card.GetProperty("mine").GetBoolean()));
        Assert.Equal(["game"], card.GetProperty("kinds").EnumerateArray().Select(k => k.GetString()));
        // Nobody chose a cover, so it is the first work that has a picture, with that work's color. The peeks are others, small.
        Assert.Equal(($"/api/games/{waves}/media/{picture}/w640", "A boat", false, "#123456"), (card.GetProperty("cover").GetProperty("url").GetString(),
            card.GetProperty("cover").GetProperty("alt").GetString(), card.GetProperty("cover").GetProperty("uploaded").GetBoolean(),
            card.GetProperty("cover").GetProperty("color").GetString()));
        Assert.Equal([maze], card.GetProperty("peek").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()));
        Assert.Equal($"/api/games/{maze}/media/{small}/thumb", card.GetProperty("peek")[0].GetProperty("imageUrl").GetString());
        Assert.Equal(JsonValueKind.Null, all.GetProperty("items")[0].GetProperty("cover").ValueKind);

        foreach (var (query, found) in new (string, Guid[])[]
                 {
                     ("?q=coast", [coast]), ("?q=salt", [coast]), ("?q=wav", [coast]), ("?q=maze", [puzzles, coast]), ("?q=100%25", [puzzles]),
                     ("?q=maze%20quiet", []), ($"?q={people.Accounts.Handle("bea")}", [poems]), ("?q=nothing", []),
                     ("?kind=game", [poems, puzzles, coast]), ("?kind=game&color=red", [puzzles]), ("?color=green", []),
                     ($"?maker={people.Accounts.Personal("bea")}", [poems]), ("?mine=true", []), ("?following=true", [])
                 })
            Assert.Equal(found, Ids(await ReadAsync(guest, query)));
        // Words of a title count more than how new a collection is.
        var maize = await SaveAsync(bea, "Maze of poems", [tides]);
        await SaveAsync(bea, "Another", [maze]);
        Assert.Equal(maize, Ids(await ReadAsync(guest, "?q=maze"))[0]);
        // What a color would find doesn't depend on the color that is chosen.
        Assert.Equal(["red", "blue"], (await ReadAsync(guest, "?color=blue")).GetProperty("colors").EnumerateArray().Select(c => c.GetString()));

        Assert.Equal([link, own, puzzles, coast], Ids(await ReadAsync(ada, "?mine=true")));
        Assert.Equal([own, puzzles], Ids(await ReadAsync(ada, "?mine=true&color=red")));
        Assert.DoesNotContain(own, Ids(await ReadAsync(ada)));
        await db.RelateAsync(people.Accounts.Personal("ada"), RelationKinds.Follow, people.Accounts.Personal("bea"));
        Assert.Equal(3, Ids(await ReadAsync(ada, "?following=true")).Length);
        Assert.Empty(Ids(await ReadAsync(bea, "?following=true")));

        foreach (var query in new[] { "?color=beige", "?sort=popular", "?cursor=v1.games", "?q=" + new string('a', 101) })
            await TeamPeople.AssertProblemAsync(await guest.GetAsync("/api/collections" + query), HttpStatusCode.BadRequest, "invalid-request");
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/api/collections?kind=poem")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/api/collections?kind=image")).StatusCode);
        await TeamPeople.AssertProblemAsync(await ada.PutAsJsonAsync($"/api/collections/{Guid.NewGuid()}",
            new { title = "Red", visibility = "private", color = "red", revision = 0, items = Array.Empty<object>() }),
            HttpStatusCode.BadRequest, "invalid-request");

        // A title that the card leaves out doesn't lead to a collection either.
        await db.Games.Where(g => g.Id == waves).ExecuteUpdateAsync(set => set.SetProperty(g => g.LiveSuitability, ContentRating.Mature));
        Assert.Empty(Ids(await ReadAsync(guest, "?q=waves")));
        await db.Games.Where(g => g.Id == waves).ExecuteUpdateAsync(set => set.SetProperty(g => g.LiveSuitability, ContentRating.General));
        await db.Set<Profile>().Where(p => p.Id == workspace).ExecuteUpdateAsync(set => set.SetProperty(p => p.Hidden, true));
        Assert.Empty(Ids(await ReadAsync(guest, "?q=waves")));
        await db.Set<Profile>().Where(p => p.Id == workspace).ExecuteUpdateAsync(set => set.SetProperty(p => p.Hidden, false));
        Assert.Equal([coast], Ids(await ReadAsync(guest, "?q=waves")));

        // A work that is taken away counts no more, and neither does its picture.
        await db.Games.Where(g => g.Id == waves).ExecuteUpdateAsync(set => set.SetProperty(g => g.IsPublished, false));
        var less = (await ReadAsync(guest, "?q=coast")).GetProperty("items")[0];
        Assert.Equal(2, less.GetProperty("works").GetInt32());
        Assert.Contains(maze.ToString(), less.GetProperty("cover").GetProperty("url").GetString());
        Assert.Empty(less.GetProperty("peek").EnumerateArray());
        Assert.Empty(Ids(await ReadAsync(guest, "?q=waves")));
    }

    [PostgresFact]
    public async Task A_work_that_goes_offline_comes_back_to_its_place()
    {
        await using var people = await StartAsync();
        using var ada = people.As("ada");
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("works", "ada");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var works = new List<Guid>();
        for (var i = 0; i < 4; i++) works.Add(await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: $"Work {i}"));
        var id = Guid.NewGuid();
        var path = $"/api/collections/{id}";
        async Task SaveAsync(long revision, Guid[] items, Guid? coverId = null, string title = "Shelf") =>
            (await ada.PutAsJsonAsync(path, new
            {
                title, visibility = "public", revision, coverId, items = items.Select(work => new { id = work, note = "About " + works.IndexOf(work) })
            })).EnsureSuccessStatusCode();
        async Task<Guid[]> InsideAsync() => [.. (await ada.GetFromJsonAsync<JsonElement>(path)).GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("work").GetProperty("id").GetGuid())];
        Task ShowAsync(bool shown, params Guid[] ids) => db.Games.Where(g => ids.Contains(g.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.IsPublished, shown));

        await SaveAsync(0, [.. works], coverId: works[1]);
        await ShowAsync(false, works[1]);
        Assert.Equal([works[0], works[2], works[3]], await InsideAsync());
        // Its owner changes what they see: another title, and one work less.
        await SaveAsync(1, [works[0], works[2]], title: "Quiet shelf");
        await ShowAsync(true, works[1]);
        Assert.Equal([works[0], works[1], works[2]], await InsideAsync());
        var back = await guest.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(("Quiet shelf", works[1], "About 1"), (back.GetProperty("title").GetString(), back.GetProperty("coverId").GetGuid(),
            back.GetProperty("items")[1].GetProperty("note").GetString()));

        // With nothing left to open it is in no list, and its owner still finds it.
        Assert.Equal([id], Ids(await ReadAsync(guest)));
        await ShowAsync(false, [.. works]);
        Assert.Empty(Ids(await ReadAsync(guest)));
        Assert.DoesNotContain(id.ToString(), await guest.GetStringAsync("/sitemap.xml"));
        Assert.Equal([id], Ids(await ReadAsync(ada, "?mine=true")));
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(path)).StatusCode);
        await SaveAsync(2, []);
        await ShowAsync(true, [.. works]);
        Assert.Equal([works[0], works[1], works[2]], await InsideAsync());
        Assert.Contains(id.ToString(), await guest.GetStringAsync("/sitemap.xml"));
        // What the owner sees and leaves out is gone.
        await SaveAsync(3, [works[2]]);
        Assert.Equal([works[2]], await InsideAsync());
    }

    [PostgresFact]
    public async Task Pages_continue_the_same_order_also_when_it_is_shuffled()
    {
        await using var people = await StartAsync();
        using var guest = people.Anonymous();
        await using var db = people.Db();
        await db.KnowAsync(people.Accounts.Personal("ada"), "ada", people.Accounts.Handle("ada"));
        var work = await PlayableGames.SeedAsync(db, people.Accounts.Team("works", "ada"), GameAudience.Public);
        var start = DateTimeOffset.UtcNow.AddDays(-1);
        for (var i = 0; i < 60; i++)
            db.Set<ExhibitionRecord>().Add(new ExhibitionRecord
            {
                Id = Guid.NewGuid(), Owner = "ada", Title = $"Shelf {i}", Visibility = CollectionVisibility.Public, Revision = 1,
                WorkIds = [work], UpdatedAt = start.AddMinutes(i)
            });
        await db.SaveChangesAsync();
        var newest = await db.Set<ExhibitionRecord>().OrderByDescending(c => c.UpdatedAt).Select(c => c.Id).ToArrayAsync();

        async Task<Guid[]> AllAsync(string sort)
        {
            var (found, cursor) = (new List<Guid>(), "");
            for (var pages = 0; cursor is not null; pages++)
            {
                Assert.True(pages < 3);
                var page = await ReadAsync(guest, $"?sort={sort}{cursor}");
                Assert.Equal(60, page.GetProperty("total").GetInt32());
                found.AddRange(Ids(page));
                cursor = page.GetProperty("nextCursor").GetString() is { } next ? "&cursor=" + next : null;
                // One that is added meanwhile waits for a new list.
                db.Set<ExhibitionRecord>().Add(new ExhibitionRecord
                {
                    Id = Guid.NewGuid(), Owner = "ada", Title = "Later", Visibility = CollectionVisibility.Private, UpdatedAt = DateTimeOffset.UtcNow
                });
                await db.SaveChangesAsync();
            }
            return [.. found];
        }
        Assert.Equal(newest, await AllAsync("new"));
        var (first, second) = (await AllAsync("shuffle"), await AllAsync("shuffle"));
        Assert.Equivalent(newest, first, strict: true);
        Assert.Equivalent(newest, second, strict: true);
        Assert.NotEqual(newest, first);
        Assert.NotEqual(first, second);
    }

    [PostgresFact]
    public async Task A_saved_collection_stays_with_the_person_while_they_may_open_it()
    {
        await using var people = await StartAsync();
        using var ada = people.As("ada");
        using var bea = people.As("bea");
        using var guest = people.Anonymous();
        people.Accounts.Publish(people.Accounts.Team("works", "ada"));
        var first = await SaveAsync(ada, "First", []);
        var link = await SaveAsync(ada, "By link", [], "unlisted");
        var own = await SaveAsync(ada, "Drafts", [], "private");

        async Task<HttpStatusCode> KeepAsync(HttpClient client, Guid id) =>
            (await client.PutAsJsonAsync($"/api/bookmarks/collections/{id}", new { })).StatusCode;
        async Task<Guid[]> SavedAsync(HttpClient client) => Ids(await client.GetFromJsonAsync<JsonElement>("/api/bookmarks/collections"));

        Assert.Equal(HttpStatusCode.Unauthorized, await KeepAsync(guest, first));
        Assert.Equal(HttpStatusCode.NotFound, await KeepAsync(bea, own));
        Assert.Equal(HttpStatusCode.NotFound, await KeepAsync(bea, Guid.NewGuid()));
        foreach (var id in new[] { first, link, first })
            Assert.Equal(HttpStatusCode.NoContent, await KeepAsync(bea, id));
        Assert.Equal([link, first], await SavedAsync(bea));
        Assert.Empty(await SavedAsync(ada));
        // The works they saved are another list.
        Assert.Empty((await bea.GetFromJsonAsync<JsonElement>("/api/bookmarks")).EnumerateArray());

        // A guest's browser keeps the IDs, and gets the cards for them.
        using (var resolved = await guest.PostAsJsonAsync("/api/collections/resolve", new[] { link, own, first, first }))
            Assert.Equal([link, first], Ids(await resolved.Content.ReadFromJsonAsync<JsonElement>()));
        await TeamPeople.AssertProblemAsync(await guest.PostAsJsonAsync("/api/collections/resolve",
            Enumerable.Range(0, 101).Select(_ => Guid.NewGuid())), HttpStatusCode.BadRequest, "invalid-request");

        (await ada.PutAsJsonAsync($"/api/collections/{link}",
            new { title = "By link", visibility = "private", revision = 1, items = Array.Empty<object>() })).EnsureSuccessStatusCode();
        Assert.Equal([first], await SavedAsync(bea));
        for (var again = 0; again < 2; again++)
            Assert.Equal(HttpStatusCode.NoContent, (await bea.DeleteAsync($"/api/bookmarks/collections/{link}")).StatusCode);
        (await ada.DeleteAsync($"/api/collections/{first}")).EnsureSuccessStatusCode();
        Assert.Empty(await SavedAsync(bea));
        await using var db = people.Db();
        Assert.Equal(0, await db.Set<SavedCollectionRecord>().CountAsync());
    }
}
