using System.Net;
using System.Net.Http.Json;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

/// <summary>Public titles to play and to read.</summary>
internal static class CatalogArtifact
{
    public static Task<Guid> SeedAsync(AyrportDbContext db, string workspace, string title,
        bool read = false, ContentRating? rating = null) =>
        PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: title, rating: rating,
            change: says => read ? says with { Action = "read", Categories = ["story"] } : says);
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
        await using var db = people.Db();
        var workspace = await MakerAsync(people, db);
        var work = await CatalogArtifact.SeedAsync(db, workspace, "Waves & <Wind>");
        var story = await CatalogArtifact.SeedAsync(db, workspace, "Harbour", read: true);
        var mature = await CatalogArtifact.SeedAsync(db, workspace, "Night", read: true, rating: Mature);
        var team = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Team, title: "Ours");
        var cover = await PlayableWorks.PictureAsync(db, work);

        // The same under its id, and under its maker's handle or one that they had before.
        foreach (var page in Pages(work))
        {
            using var answer = await guest.GetAsync(page);
            var head = await answer.Content.ReadAsStringAsync();
            Assert.Equal("text/html", answer.Content.Headers.ContentType?.MediaType);
            Assert.Contains("<title>Waves &amp; &lt;Wind&gt; · Ayrport</title>", head);
            Assert.Contains($"<link rel=\"canonical\" href=\"{Address(work)}\">", head);
            Assert.Contains("<meta property=\"og:description\" content=\"A test game.\">", head);
            Assert.Contains($"<meta property=\"og:image\" content=\"{App}/api/works/{work}/media/{cover}/preview\">", head);
            Assert.Contains("<meta property=\"og:image:alt\" content=\"A boat\">", head);
            Assert.DoesNotContain("noindex", head);
            Assert.Contains("application/ld+json", head);
            Assert.Contains("VideoGame", head);
            var preview = await guest.GetStringAsync(page + "/preview");
            Assert.Contains("<h1 dir=\"auto\">Waves &amp; &lt;Wind&gt;</h1>", preview);
            Assert.DoesNotContain("Ours", preview);
        }

        var written = await guest.GetStringAsync($"/api/pages/titles/{story}");
        Assert.Contains(Address(story), written);
        Assert.Contains("<meta property=\"og:type\" content=\"article\">", written);

        // Not even to someone who may open it: other sites would show it to everybody.
        using var member = people.As("curator");
        foreach (var reader in new[] { guest, member })
            foreach (var page in new[] { mature, team, Guid.NewGuid() }.SelectMany(Pages))
            {
                Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(page)).StatusCode);
                Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(page + "/preview")).StatusCode);
            }

        // Play pauses when the month's traffic is used, and the page stays.
        people.Accounts.Publish(workspace, limits: new() { ["monthly_delivery_mb"] = 0 });
        Assert.Contains("Waves", await guest.GetStringAsync($"/api/pages/titles/{work}"));
        await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        foreach (var page in Pages(work)) Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(page)).StatusCode);
    }

    [PostgresFact]
    public async Task Any_site_may_frame_the_card_of_a_public_title_which_opens_it_here()
    {
        await using var people = await StartAsync();
        using var guest = people.Anonymous();
        await using var db = people.Db();
        var workspace = await MakerAsync(people, db);
        var work = await CatalogArtifact.SeedAsync(db, workspace, "Waves & <Wind>");
        var story = await CatalogArtifact.SeedAsync(db, workspace, "Harbour", read: true);
        var mature = await CatalogArtifact.SeedAsync(db, workspace, "Night", read: true, rating: Mature);
        var team = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Team, title: "Ours");
        var cover = await PlayableWorks.PictureAsync(db, work);

        using var answer = await guest.GetAsync($"/api/pages/titles/{work}/card");
        var card = await answer.Content.ReadAsStringAsync();
        Assert.Equal("text/html", answer.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<h1 dir=\"auto\">Waves &amp; &lt;Wind&gt;</h1>", card);
        Assert.Contains($"<img src=\"/api/works/{work}/media/{cover}/preview\" alt=\"A boat\">", card);
        Assert.Contains($"<a href=\"{Address(work)}\" target=\"_blank\" rel=\"noopener\">Play on Ayrport</a>", card);
        var policy = answer.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'none'; img-src 'self';", policy);
        Assert.EndsWith("frame-ancestors *", policy);
        Assert.DoesNotContain("script", policy + card);
        Assert.Equal("noindex", answer.Headers.GetValues("X-Robots-Tag").Single());

        Assert.Contains($"{Address(story)}\" target=\"_blank\" rel=\"noopener\">Read on Ayrport",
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
        await using var db = people.Db();
        var workspace = await MakerAsync(people, db);
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Unlisted, title: "Playtest");

        Assert.Contains("Playtest", await guest.GetStringAsync($"/api/works/{work}"));
        (await friend.PostAsJsonAsync($"/api/works/{work}/comments", new { text = "The jump is late", clientRequestId = Guid.NewGuid() }))
            .EnsureSuccessStatusCode();
        Assert.Contains("The jump is late", await guest.GetStringAsync($"/api/works/{work}/comments"));
        var head = await guest.GetStringAsync($"/api/pages/titles/{work}");
        Assert.Contains("<title>Playtest · Ayrport</title>", head);
        // Its maker isn't named, so its address isn't on their page.
        Assert.Contains($"<link rel=\"canonical\" href=\"{App}/artifacts/{work}\">", head);
        Assert.Contains("<meta name=\"robots\" content=\"noindex\">", head);
        Assert.DoesNotContain("application/ld+json", head);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/pages/titles/{work}/preview")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/pages/titles/{work}/card")).StatusCode);
        foreach (var list in new[] { "/api/works", "/sitemap.xml" })
        {
            var listed = await guest.GetStringAsync(list);
            Assert.DoesNotContain(work.ToString(), listed);
            Assert.DoesNotContain(work.ToString("N"), listed);
        }

        await db.HideAsync(workspace);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/works/{work}")).StatusCode);
    }

    [PostgresFact]
    public async Task A_maker_has_a_head_once_something_of_theirs_is_public()
    {
        await using var people = await StartAsync();
        using var guest = people.Anonymous();
        await using var db = people.Db();
        var (workspace, quiet) = (await MakerAsync(people, db), people.Accounts.Team("quiet", "curator"));
        await db.KnowAsync(quiet, handle: "quiet-works");
        await db.Set<Profile>().Where(p => p.Id == workspace).ExecuteUpdateAsync(set => set
            .SetProperty(p => p.Bio, "Games about the sea").SetProperty(p => p.Picture, "p-1"));
        await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);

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
        await using var db = people.Db();
        var (workspace, lapsed) = (await MakerAsync(people, db), people.Accounts.Team("lapsed", "curator"));
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Waves");
        var other = await PlayableWorks.SeedAsync(db, lapsed, WorkAudience.Public);
        var secret = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Private);
        var mature = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, rating: Mature);
        var shelves = new Dictionary<string, Guid>();
        foreach (var visibility in new[] { "public", "unlisted", "private" })
        {
            shelves[visibility] = Guid.NewGuid();
            (await owner.PutAsJsonAsync($"/api/collections/{shelves[visibility]}",
                new { title = "Quiet games", revision = 0, visibility, items = new[] { new { id = work } } })).EnsureSuccessStatusCode();
        }

        var sitemap = await guest.GetStringAsync("/sitemap.xml");
        Assert.Contains($"<loc>{Address(work)}</loc>", sitemap);
        Assert.Contains($"<loc>{App}/collections/{shelves["public"]}</loc>", sitemap);
        foreach (var id in new[] { other, secret, mature }) Assert.DoesNotContain(id.ToString("N"), sitemap);
        foreach (var visibility in new[] { "unlisted", "private" }) Assert.DoesNotContain(shelves[visibility].ToString(), sitemap);

        var listed = await guest.GetStringAsync($"/api/pages/collections/{shelves["public"]}");
        Assert.Contains("<title>Quiet games · Ayrport</title>", listed);
        Assert.Contains("content=\"Waves\"", listed);
        Assert.DoesNotContain("noindex", listed);
        Assert.Contains("<meta name=\"robots\" content=\"noindex\">",
            await guest.GetStringAsync($"/api/pages/collections/{shelves["unlisted"]}"));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/pages/collections/{shelves["private"]}")).StatusCode);

        var robots = await guest.GetStringAsync("/robots.txt");
        foreach (var start in new[] { "/artifacts/*/open", "/u/*/*/open" }) Assert.Contains($"Disallow: {start}\n", robots);
        Assert.EndsWith($"\nSitemap: {App}/sitemap.xml\n", robots);
    }

    [PostgresFact]
    public async Task A_private_instance_tells_strangers_and_search_engines_nothing()
    {
        await using var people = await StartAsync(new() { ["Features:PublicAccess"] = "false" });
        using var guest = people.Anonymous();
        await using var db = people.Db();
        var workspace = await MakerAsync(people, db);
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);

        Assert.Equal("User-agent: *\nDisallow: /\n", await guest.GetStringAsync("/robots.txt"));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/sitemap.xml")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/pages/titles/{work}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync($"/api/pages/titles/{work}/card")).StatusCode);
    }

    private static Task<TeamPeople> StartAsync(Dictionary<string, string?>? settings = null) =>
        TeamPeople.CreateAsync((connection, subject, claims) => new AyrportApiFactory(
            new(settings ?? [])
            {
                ["ConnectionStrings:Database"] = connection
            }, configure: builder => builder.UseTestSubject(subject, claims)));

    /// <summary>A Team that may publish, whose handle was "tide" before.</summary>
    private static async Task<string> MakerAsync(TeamPeople people, AyrportDbContext db)
    {
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await db.KnowAsync(workspace, handle: "tide-works", name: "Tide & Co");
        await db.Set<Profile>().Where(p => p.Id == workspace)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.OldHandles, ["tide"]));
        return workspace;
    }

    private static string Slug(Guid work) => $"game-{work:N}";

    private static string Address(Guid work) => $"{App}/u/tide-works/{Slug(work)}";

    private static string[] Pages(Guid work) =>
        [$"/api/pages/titles/{work}", $"/api/pages/makers/tide-works/{Slug(work)}", $"/api/pages/makers/Tide/{Slug(work)}"];

    private static ContentRating Mature => new(ContentRating.ForAdults, ["violence"]);
}
