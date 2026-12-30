using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

public sealed class ArtifactCatalogTests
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
        var next = page.Next("music", "popular");
        Assert.Equal(new WorkCursor(1, now), WorkCursor.Parse(next, now, "music", "popular"));
        Assert.Null(WorkCursor.Parse(next, now, "games", "popular"));
        Assert.Null(WorkCursor.Parse(next, now, "music", "new"));
        Assert.Null(WorkCursor.Parse(next, now));
        Assert.Null(WorkCursor.Parse(page.Next(), now, "music", "popular"));
    }

    [PostgresFact]
    public async Task Both_catalogs_project_only_a_live_visible_profile_and_match_each_hybrid_once()
    {
        await using var people = await TeamPeople.CreateAsync();
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("studio", "artist");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Fireflies");
        var hidden = await PlayableGames.SeedAsync(db, workspace, GameAudience.Private);
        await PlayableGames.SeedAsync(db, workspace, GameAudience.Unlisted);
        await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, published: false);
        var profile = new ArtifactProfile("listen", ["music", "animation"], ["preferences"], ["secret-route"],
            [new("first", "clip", "Unreviewed", 3)]);
        foreach (var release in db.GameReleases.Local) release.ArtifactJson = profile.ToJson();
        var next = new GameReleaseRecord
        {
            GameId = id, Id = Guid.NewGuid(), StorageKey = "pending", Sha256 = new string('d', 64),
            CreatedAt = DateTimeOffset.UtcNow, IsValidated = true, ValidatedAt = DateTimeOffset.UtcNow,
            ArtifactJson = new ArtifactProfile("read", ["poem"], [], [], []).ToJson()
        };
        db.GameReleases.Add(next);
        await db.SaveChangesAsync();

        static void Check(JsonElement card, Guid id)
        {
            Assert.Equal(id, card.GetProperty("id").GetGuid());
            var artifact = card.GetProperty("artifact");
            Assert.Equal("listen", artifact.GetProperty("action").GetString());
            Assert.Equal(["music", "animation"], artifact.GetProperty("categories").Deserialize<string[]>()!);
            Assert.Equal(2, artifact.EnumerateObject().Count());
            Assert.DoesNotContain("secret-route", card.GetRawText());
            Assert.DoesNotContain("Unreviewed", card.GetRawText());
        }

        async Task<IReadOnlyList<JsonElement>> Browse(string url) =>
            (await guest.GetFromJsonAsync<ListPage<JsonElement>>(url))!.Items;
        Check(await guest.GetFromJsonAsync<JsonElement>($"/api/games/{id}"), id);
        var head = await guest.GetStringAsync($"/api/pages/titles/{id}");
        Assert.Contains($"/artifacts/{id}", head);
        Assert.Contains("MusicRecording", head);
        Assert.DoesNotContain("gamePlatform", head);
        Assert.DoesNotContain("secret-route", head);
        var sitemap = await guest.GetStringAsync("/sitemap.xml");
        Assert.Contains($"/artifacts/{id}", sitemap);
        Assert.DoesNotContain($"/games/{id}", sitemap);
        Assert.DoesNotContain(hidden.ToString(), sitemap);
        var embed = await guest.GetStringAsync($"/api/pages/titles/{id}/card");
        Assert.Contains($"artifacts/{id}", embed);
        Assert.Contains("Listen on", embed);
        foreach (var path in new[] { "/api/games", "/api/works" })
        {
            Check(Assert.Single(await Browse(path + "?category=animation")), id);
            Check(Assert.Single(await Browse(path + "?category=music&q=ANIMATION%20Fireflies")), id);
            Assert.Empty(await Browse(path + "?category=anim"));
            Assert.Empty(await Browse(path + "?category=poem"));
            Assert.False((await guest.GetAsync(path + "?category=music,animation")).IsSuccessStatusCode);
        }

        var game = db.Games.Where(g => g.Id == id);
        await game.ExecuteUpdateAsync(set => set.SetProperty(g => g.ActiveReleaseId, next.Id));
        foreach (var path in new[] { "/api/games", "/api/works" })
        {
            Assert.Empty(await Browse(path + "?category=music"));
            var card = Assert.Single(await Browse(path + "?category=poem"));
            Assert.Equal("read", card.GetProperty("artifact").GetProperty("action").GetString());
        }
        await game.ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Empty(await Browse("/api/games?category=poem"));
        Assert.Empty(await Browse("/api/works?category=poem"));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/games/{id}")).StatusCode);
    }
}
