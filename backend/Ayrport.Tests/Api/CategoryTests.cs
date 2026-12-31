using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;

namespace Ayrport.Tests.Api;

public sealed class CategoryTests
{
    [Fact]
    public void Category_pages_are_versioned_and_bound_to_the_filter_and_sort()
    {
        var now = DateTimeOffset.UtcNow;
        var key = new CatalogCursor(9, now, Guid.NewGuid());
        var token = key.Token("music", "top");
        Assert.Equal(key, CatalogCursor.Parse(token, "music", "top"));
        Assert.Null(CatalogCursor.Parse(token, "games", "top"));
        Assert.Null(CatalogCursor.Parse(token, "music", "new"));
        Assert.Null(CatalogCursor.Parse(token));
        Assert.Null(CatalogCursor.Parse(key.ToString(), "music", "top"));

        var page = new WorkCursor(0, now);
        var next = page.Next("music");
        Assert.Equal(new WorkCursor(1, now), WorkCursor.Parse(next, now, "music"));
        Assert.Null(WorkCursor.Parse(next, now, "games"));
        Assert.Null(WorkCursor.Parse(next, now));
        Assert.Null(WorkCursor.Parse(page.Next(), now, "music"));
    }

    [PostgresFact]
    public async Task Both_lists_find_a_work_by_each_of_its_categories_and_say_what_its_live_version_says()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("studio", "artist");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Fireflies", change: says => says with
        {
            Action = "listen", Categories = ["music", "animation"], Chapters = [new("one", "One", "index.html?secret-chapter")],
            Previews = [TestVersions.Excerpt(title: "A few bars")]
        });
        var hidden = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Private);
        await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Unlisted);
        await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, published: false);
        var next = TestVersions.Release(id, TestVersions.Kind("read", "poem")(TestVersions.Says("Fireflies", "2.0.0")));
        db.WorkReleases.Add(next);
        await db.SaveChangesAsync();

        static void Check(JsonElement card, Guid id)
        {
            Assert.Equal(id, card.GetProperty("id").GetGuid());
            Assert.Equal("listen", card.GetProperty("action").GetString());
            Assert.Equal(["music", "animation"], card.GetProperty("categories").Deserialize<string[]>()!);
            Assert.DoesNotContain("secret-chapter", card.GetRawText());
            Assert.DoesNotContain("A few bars", card.GetRawText());
        }

        async Task<IReadOnlyList<JsonElement>> Browse(string url) =>
            (await guest.GetFromJsonAsync<ListPage<JsonElement>>(url))!.Items;
        Check(await guest.GetFromJsonAsync<JsonElement>($"/api/works/{id}"), id);
        var head = await guest.GetStringAsync($"/api/pages/titles/{id}");
        var address = $"/u/{workspace.Replace('_', '-')}/{db.Works.Local.Single(w => w.Id == id).Slug}";
        Assert.Contains(address, head);
        Assert.Contains("MusicRecording", head);
        Assert.DoesNotContain("gamePlatform", head);
        Assert.DoesNotContain("secret-chapter", head);
        var sitemap = await guest.GetStringAsync("/sitemap.xml");
        Assert.Contains(address, sitemap);
        Assert.DoesNotContain(hidden.ToString("N"), sitemap);
        var embed = await guest.GetStringAsync($"/api/pages/titles/{id}/card");
        Assert.Contains(address, embed);
        Assert.Contains("Listen on", embed);
        string[] lists = ["/api/works", $"/api/makers/{workspace}/works"];
        foreach (var path in lists)
        {
            Check(Assert.Single(await Browse(path + "?category=animation")), id);
            Check(Assert.Single(await Browse(path + "?category=music&q=ANIMATION%20Fireflies")), id);
            Assert.Empty(await Browse(path + "?category=anim"));
            Assert.Empty(await Browse(path + "?category=poem"));
            Assert.Empty(await Browse(path + "?category=music,animation"));
            Assert.Equal(HttpStatusCode.BadRequest, (await guest.GetAsync(path + "?category=" + new string('a', 101))).StatusCode);
        }

        var work = db.Works.Local.Single(w => w.Id == id);
        work.Describe(next);
        work.ActiveReleaseId = next.Id;
        await db.SaveChangesAsync();
        foreach (var path in lists)
        {
            Assert.Empty(await Browse(path + "?category=music"));
            var card = Assert.Single(await Browse(path + "?category=poem"));
            Assert.Equal("read", card.GetProperty("action").GetString());
        }
        work.HiddenAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        Assert.Empty(await Browse("/api/works?category=poem"));
        Assert.Empty(await Browse(lists[1] + "?category=poem"));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/works/{id}")).StatusCode);
    }
}
