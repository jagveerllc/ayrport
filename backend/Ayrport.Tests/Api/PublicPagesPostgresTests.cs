using System.Net;
using System.Net.Http.Json;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>Two launch actions on the same catalog kind and release format.</summary>
internal static class CatalogArtifact
{
    public static async Task<Guid> SeedAsync(AyrportDbContext db, string workspace, string title,
        bool read = false, ContentRating? rating = null)
    {
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: title, rating: rating);
        var release = db.GameReleases.Local.Single(r => r.GameId == id);
        release.ArtifactJson = read
            ? """{"schemaVersion":3,"runtime":"web","entrypoint":"index.html","action":"read","categories":["story"]}"""
            : """{"schemaVersion":3,"runtime":"web","entrypoint":"index.html","action":"play","categories":["game"]}""";
        await db.SaveChangesAsync();
        return id;
    }
}

/// <summary>What link previews and search engines read of public pages, and nothing of the others.</summary>
public sealed class PublicPagesPostgresTests
{
    private const string App = "http://app.ayrport.localhost:4200";

    [PostgresFact]
    public async Task A_public_title_has_a_head_of_its_own_and_every_other_page_has_none()
    {
        await using var people = await StartAsync();
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await CatalogArtifact.SeedAsync(db, workspace, "Waves & <Wind>");
        var story = await CatalogArtifact.SeedAsync(db, workspace, "Harbour", read: true);
        var mature = await CatalogArtifact.SeedAsync(db, workspace, "Night", read: true, rating: Mature);
        var team = await PlayableGames.SeedAsync(db, workspace, GameAudience.Team, title: "Ours");
        var cover = await PlayableGames.PictureAsync(db, game);

        using var answer = await guest.GetAsync($"/api/pages/titles/{game}");
        var head = await answer.Content.ReadAsStringAsync();
        Assert.Equal("text/html", answer.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<title>Waves &amp; &lt;Wind&gt; · Ayrport</title>", head);
        Assert.Contains($"<link rel=\"canonical\" href=\"{App}/artifacts/{game}\">", head);
        Assert.Contains("<meta property=\"og:description\" content=\"A test game.\">", head);
        Assert.Contains($"<meta property=\"og:image\" content=\"{App}/api/games/{game}/media/{cover}/w640\">", head);
        Assert.Contains("<meta property=\"og:image:alt\" content=\"A boat\">", head);
        Assert.DoesNotContain("noindex", head);
        Assert.Contains("application/ld+json", head);
        Assert.Contains("VideoGame", head);
        var preview = await guest.GetStringAsync($"/api/pages/titles/{game}/preview");
        Assert.Contains("<h1 dir=\"auto\">Waves &amp; &lt;Wind&gt;</h1>", preview);
        Assert.DoesNotContain("Ours", preview);

        await db.Games.Where(g => g.Id == story).ExecuteUpdateAsync(s => s.SetProperty(g => g.FirstPublishedAt, g => g.CreatedAt));
        var written = await guest.GetStringAsync($"/api/pages/titles/{story}");
        Assert.Contains($"{App}/artifacts/{story}", written);
        Assert.Contains("<meta property=\"og:type\" content=\"article\">", written);

        foreach (var id in new[] { mature, team, Guid.NewGuid() })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/pages/titles/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/pages/titles/{id}/preview")).StatusCode);
        }
        // Not even to someone who may open it: other sites would show it to everybody.
        using var member = people.As("curator");
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/pages/titles/{team}")).StatusCode);

        // Play pauses when the month's traffic is used, and the page stays.
        people.Accounts.Publish(workspace, limits: new() { ["monthly_delivery_mb"] = 0 });
        Assert.Contains("Waves", await guest.GetStringAsync($"/api/pages/titles/{game}"));
        await db.Games.Where(g => g.Id == game).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/pages/titles/{game}")).StatusCode);
    }

    [PostgresFact]
    public async Task Any_site_may_frame_the_card_of_a_public_title_which_opens_it_here()
    {
        await using var people = await StartAsync();
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await CatalogArtifact.SeedAsync(db, workspace, "Waves & <Wind>");
        var story = await CatalogArtifact.SeedAsync(db, workspace, "Harbour", read: true);
        var mature = await CatalogArtifact.SeedAsync(db, workspace, "Night", read: true, rating: Mature);
        var team = await PlayableGames.SeedAsync(db, workspace, GameAudience.Team, title: "Ours");
        var cover = await PlayableGames.PictureAsync(db, game);

        using var answer = await guest.GetAsync($"/api/pages/titles/{game}/card");
        var card = await answer.Content.ReadAsStringAsync();
        Assert.Equal("text/html", answer.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<h1 dir=\"auto\">Waves &amp; &lt;Wind&gt;</h1>", card);
        Assert.Contains($"<img src=\"/api/games/{game}/media/{cover}/w640\" alt=\"A boat\">", card);
        Assert.Contains($"<a href=\"{App}/artifacts/{game}\" target=\"_blank\" rel=\"noopener\">Play on Ayrport</a>", card);
        var policy = answer.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'none'; img-src 'self';", policy);
        Assert.EndsWith("frame-ancestors *", policy);
        Assert.DoesNotContain("script", policy + card);
        Assert.Equal("noindex", answer.Headers.GetValues("X-Robots-Tag").Single());

        Assert.Contains($"{App}/artifacts/{story}\" target=\"_blank\" rel=\"noopener\">Read on Ayrport",
            await guest.GetStringAsync($"/api/pages/titles/{story}/card"));
        foreach (var id in new[] { mature, team, Guid.NewGuid() })
        {
            using var gone = await guest.GetAsync($"/api/pages/titles/{id}/card");
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
            var page = await gone.Content.ReadAsStringAsync();
            Assert.Contains("available any more", page);
            Assert.DoesNotContain(id.ToString(), page);
        }
    }

    [PostgresFact]
    public async Task An_unlisted_title_opens_for_anyone_with_the_link_and_is_found_nowhere()
    {
        await using var people = await StartAsync();
        using var guest = people.Anonymous();
        using var friend = people.As("friend");
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Unlisted, title: "Playtest");

        Assert.Contains("Playtest", await guest.GetStringAsync($"/api/games/{game}"));
        (await friend.PostAsJsonAsync($"/api/games/{game}/comments", new { text = "The jump is late", clientRequestId = Guid.NewGuid() }))
            .EnsureSuccessStatusCode();
        Assert.Contains("The jump is late", await guest.GetStringAsync($"/api/games/{game}/comments"));
        var head = await guest.GetStringAsync($"/api/pages/titles/{game}");
        Assert.Contains("<title>Playtest · Ayrport</title>", head);
        Assert.Contains("<meta name=\"robots\" content=\"noindex\">", head);
        Assert.DoesNotContain("application/ld+json", head);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/pages/titles/{game}/preview")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/pages/titles/{game}/card")).StatusCode);
        foreach (var list in new[] { "/api/games", "/api/works", "/sitemap.xml" })
            Assert.DoesNotContain(game.ToString(), await guest.GetStringAsync(list));

        await db.HideAsync(workspace);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/games/{game}")).StatusCode);
    }

    [PostgresFact]
    public async Task A_maker_has_a_head_once_something_of_theirs_is_public()
    {
        await using var people = await StartAsync();
        using var guest = people.Anonymous();
        var (workspace, quiet) = (people.Accounts.Team("works", "curator"), people.Accounts.Team("quiet", "curator"));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        await db.KnowAsync(workspace, handle: "tide-works", name: "Tide & Co");
        await db.KnowAsync(quiet, handle: "quiet-works");
        await db.Set<Profile>().Where(p => p.Id == workspace).ExecuteUpdateAsync(set => set
            .SetProperty(p => p.Bio, "Games about the sea").SetProperty(p => p.OldHandles, ["tide"]).SetProperty(p => p.Picture, "p-1"));
        await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);

        foreach (var handle in new[] { "tide-works", "Tide" })
        {
            var head = await guest.GetStringAsync($"/api/pages/profiles/{handle}");
            Assert.Contains("<title>Tide &amp; Co (@tide-works) · Ayrport</title>", head);
            Assert.Contains($"<link rel=\"canonical\" href=\"{App}/u/tide-works\">", head);
            Assert.Contains("content=\"Games about the sea\"", head);
            Assert.Contains($"content=\"{App}/api/pictures/p-1\"", head);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/api/pages/profiles/quiet-works")).StatusCode);
        await db.HideAsync(workspace);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/api/pages/profiles/tide-works")).StatusCode);
    }

    [PostgresFact]
    public async Task Search_engines_find_public_titles_and_collections_only()
    {
        await using var people = await StartAsync();
        using var owner = people.As("curator");
        using var guest = people.Anonymous();
        var (workspace, lapsed) = (people.Accounts.Team("works", "curator"), people.Accounts.Team("lapsed", "curator"));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Waves");
        var other = await PlayableGames.SeedAsync(db, lapsed, GameAudience.Public);
        var secret = await PlayableGames.SeedAsync(db, workspace, GameAudience.Private);
        var mature = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, rating: Mature);
        var shelves = new Dictionary<string, Guid>();
        foreach (var visibility in new[] { "public", "unlisted", "private" })
        {
            shelves[visibility] = Guid.NewGuid();
            (await owner.PutAsJsonAsync($"/api/collections/{shelves[visibility]}",
                new { title = "Quiet games", revision = 0, visibility, items = new[] { new { id = game } } })).EnsureSuccessStatusCode();
        }

        var sitemap = await guest.GetStringAsync("/sitemap.xml");
        Assert.Contains($"<loc>{App}/artifacts/{game}</loc>", sitemap);
        Assert.Contains($"<loc>{App}/collections/{shelves["public"]}</loc>", sitemap);
        foreach (var id in new[] { other, secret, mature, shelves["unlisted"], shelves["private"] })
            Assert.DoesNotContain(id.ToString(), sitemap);

        var listed = await guest.GetStringAsync($"/api/pages/collections/{shelves["public"]}");
        Assert.Contains("<title>Quiet games · Ayrport</title>", listed);
        Assert.Contains("content=\"Waves\"", listed);
        Assert.DoesNotContain("noindex", listed);
        Assert.Contains("<meta name=\"robots\" content=\"noindex\">",
            await guest.GetStringAsync($"/api/pages/collections/{shelves["unlisted"]}"));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/pages/collections/{shelves["private"]}")).StatusCode);

        var robots = await guest.GetStringAsync("/robots.txt");
        Assert.Contains("Disallow: /games/*/play\n", robots);
        Assert.Contains("Disallow: /artifacts/*/open\n", robots);
        Assert.EndsWith($"\nSitemap: {App}/sitemap.xml\n", robots);
    }

    [PostgresFact]
    public async Task A_private_instance_tells_strangers_and_search_engines_nothing()
    {
        await using var people = await StartAsync(new() { ["Features:PublicAccess"] = "false" });
        using var guest = people.Anonymous();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);

        Assert.Equal("User-agent: *\nDisallow: /\n", await guest.GetStringAsync("/robots.txt"));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/sitemap.xml")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/pages/titles/{game}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/pages/titles/{game}/card")).StatusCode);
    }

    private static Task<TeamPeople> StartAsync(Dictionary<string, string?>? settings = null) =>
        TeamPeople.CreateAsync((connection, subject, claims) => new AyrportApiFactory(
            new(settings ?? [])
            {
                ["ConnectionStrings:Database"] = connection
            }, configure: builder => builder.UseTestSubject(subject, claims)));

    private static ContentRating Mature => new(ContentRating.Mature, "Family bereavement");
}
