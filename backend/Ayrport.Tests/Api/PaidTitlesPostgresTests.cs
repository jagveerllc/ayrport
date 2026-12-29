using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Ayrport.Application.Gamelets;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

/// <summary>
/// Titles that the operator sells on their own: everyone who may see one sees what it is and what it costs, and only a
/// buyer gets the title itself.
/// </summary>
public sealed class PaidTitlesPostgresTests : IDisposable
{
    private const string App = "http://app.ayrport.localhost:4200";
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private readonly Dictionary<string, string?> sold = [];

    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>The titles that a test puts into <see cref="sold"/> are for sale on every host that starts after that.</summary>
    private Task<TeamPeople> StartAsync() => TeamPeople.CreateAsync((connection, subject, claims) =>
        new AyrportApiFactory(new(sold)
        {
            ["ConnectionStrings:Database"] = connection, ["Storage:Mode"] = "local", ["Storage:Root"] = root,
            ["GameDelivery:Enabled"] = "true", ["GameDelivery:RootDomain"] = "games.example.test",
            ["GameDelivery:Scheme"] = "https", ["GameDelivery:AppOrigin"] = "https://app.example.test",
            ["Stories:Reading"] = "true", ["Stories:Discovery"] = "true", ["Catalog:EnabledKinds:0"] = "game",
            ["Catalog:EnabledKinds:1"] = "story", ["Catalog:EnabledKinds:2"] = "poem", ["Catalog:EnabledKinds:3"] = "image"
        }, configure: builder => builder.UseTestSubject(subject, claims)));

    private void Sell(Guid title, string resource) => sold[$"Commerce:Resources:{title}"] = resource;

    private static async Task<JsonElement> ReadAsync(HttpClient client, string path)
    {
        using var answer = await client.GetAsync(path);
        var body = await answer.Content.ReadAsStringAsync();
        Assert.True(answer.IsSuccessStatusCode, $"{path}: {(int)answer.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string? Price(JsonElement title) => title.GetProperty("purchase") is { ValueKind: JsonValueKind.Object } purchase
        ? string.Join(", ", purchase.GetProperty("offers").EnumerateArray().Select(o => $"{o.GetProperty("kind")} {o.GetProperty("amount")} {o.GetProperty("currency")}"))
        : null;

    private static JsonElement Item(JsonElement list, Guid id) =>
        Assert.Single(list.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == id);

    [PostgresFact]
    public async Task A_page_shows_what_a_paid_title_is_and_costs_and_only_a_buyer_opens_it()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Waves");
        var picture = await PlayableGames.PictureAsync(db, game);
        var story = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Harbour",
            story: new() { Author = "Ada", Language = "en", Minutes = 5 });
        var poem = await PlayableGames.PoemAsync(db, workspace, GameAudience.Public, "Tides",
            new() { Author = "A", Language = "en", Text = "The sea\nturns and turns.", Excerpt = "The sea" });
        var secret = await PlayableGames.SeedAsync(db, workspace, GameAudience.Private, title: "Draft");
        Sell(game, "waves");
        Sell(story, "harbour");
        Sell(poem, "tides");
        Sell(secret, "draft");
        people.Accounts.Offers.Add(new("waves", "Waves", "sale", 500, "usd"));
        people.Accounts.Offers.Add(new("waves", "Waves, each month", "monthly", 200, "usd"));
        people.Accounts.Offers.Add(new("harbour", "Harbour", "sale", 300, "eur"));
        people.Accounts.Purchases[("waves", "buyer")] = people.Accounts.Purchases[("tides", "buyer")] = DateTimeOffset.UtcNow;
        using var guest = people.Anonymous();
        using var reader = people.As("reader");
        using var buyer = people.As("buyer");

        foreach (var visitor in new[] { guest, reader })
        {
            var page = await ReadAsync(visitor, $"/api/games/{game}");
            Assert.Equal(("Waves", "A test game."), (page.GetProperty("title").GetString(), page.GetProperty("description").GetString()));
            Assert.Contains($"/api/games/{game}/media/{picture}/", page.GetProperty("media").GetRawText());
            Assert.Equal("https://account.example.test/marketplace?product=ayrport&resource=waves",
                page.GetProperty("purchase").GetProperty("url").GetString());
            Assert.Equal(["sale 500 usd", "monthly 200 usd"], Price(page)!.Split(", ").OrderDescending());
            await TeamPeople.AssertProblemAsync(await visitor.PostAsync($"/api/games/{game}/launch", null),
                HttpStatusCode.PaymentRequired, "purchase-required");
            foreach (var path in new[] { "scores", "achievements", "comments", "gamelets" })
                Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/games/{game}/{path}")).StatusCode);

            Assert.Equal("sale 300 eur", Price(await ReadAsync(visitor, $"/api/stories/{story}")));
            await TeamPeople.AssertProblemAsync(await visitor.PostAsync($"/api/stories/{story}/launch", null),
                HttpStatusCode.PaymentRequired, "purchase-required");

            // Nothing is on offer for it now, so there is a page and a link, and no price.
            var words = await ReadAsync(visitor, $"/api/works/{poem}");
            Assert.Equal("", Price(words));
            Assert.Equal("The sea", words.GetProperty("edition").GetProperty("excerpt").GetString());
            Assert.DoesNotContain("turns", words.GetRawText());

            await TeamPeople.AssertProblemAsync(await visitor.GetAsync($"/api/games/{secret}"), HttpStatusCode.NotFound, "not-found");
        }

        Assert.Null(Price(await ReadAsync(buyer, $"/api/games/{game}")));
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync($"/api/games/{game}/launch", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await buyer.GetAsync($"/api/games/{game}/comments")).StatusCode);
        Assert.Contains("turns", (await ReadAsync(buyer, $"/api/works/{poem}")).GetRawText());
        // A purchase opens that title only, and a refund closes it at once.
        Assert.Equal("sale 300 eur", Price(await ReadAsync(buyer, $"/api/stories/{story}")));
        people.Accounts.Purchases.Clear();
        Assert.NotNull(Price(await ReadAsync(buyer, $"/api/games/{game}")));
        Assert.Equal(HttpStatusCode.PaymentRequired, (await buyer.PostAsync($"/api/games/{game}/launch", null)).StatusCode);

        // Without traffic nobody could open it this month, which the page says next to the price.
        people.Accounts.Publish(workspace, limits: new() { ["monthly_delivery_mb"] = 0 });
        var paused = await ReadAsync(guest, $"/api/games/{game}");
        Assert.NotNull(Price(paused));
        Assert.Equal(JsonValueKind.String, paused.GetProperty("playReturnsAt").ValueKind);
    }

    [PostgresFact]
    public async Task A_buyer_plays_a_gamelet_of_the_whole_title_and_a_graphic_that_the_operator_sells_stays_small()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Waves");
        var release = db.Games.Local.Single(g => g.Id == game).ActiveReleaseId!.Value;
        var now = DateTimeOffset.UtcNow;
        // It has no files of its own: the title's own page shows it, so it isn't a free sample.
        var slot = new GameletRecord { Id = Guid.NewGuid(), GameId = game, Slug = "tide", Slot = 1, CreatedAt = now, StateToken = Guid.NewGuid() };
        var declaration = ReleaseGameletRecord.From(release, new GameletDeclaration("tide", "Tide", "Ride a wave", 30, null), 0);
        var revision = new GameletRevisionRecord { Id = Guid.NewGuid(), GameletId = slot.Id, Title = "Tide", Objective = declaration.Objective,
            DurationSeconds = 30, Sha256 = declaration.Sha256, CreatedAt = now };
        var folder = Path.Combine(root, "releases", release.ToString("N"));
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "index.html"), "whole game");
        db.AddRange(slot, declaration, revision);
        await db.SaveChangesAsync();
        slot.ActiveRevisionId = revision.Id;
        await db.SaveChangesAsync();
        var images = new NativeImage[] { new(Guid.NewGuid(), "Wave", null), new(Guid.NewGuid(), "Another", null) };
        var art = await PlayableGames.WorkAsync(db, workspace, GameAudience.Public, "image", "Prints",
            NativeEdition.Create(new() { Author = "A", Language = "en", AllowDownload = true }, images));
        Sell(game, "waves");
        Sell(art, "prints");
        people.Accounts.Purchases[("waves", "buyer")] = DateTimeOffset.UtcNow;
        using var guest = people.Anonymous();
        using var buyer = people.As("buyer");
        var launch = $"/api/games/{game}/gamelets/{slot.Id}/launch";
        Assert.Equal(HttpStatusCode.NotFound, (await guest.PostAsJsonAsync(launch, new { revisionId = revision.Id })).StatusCode);
        var started = await buyer.PostAsJsonAsync(launch, new { revisionId = revision.Id });
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var opened = await started.Content.ReadFromJsonAsync<JsonElement>();
        var origin = opened.GetProperty("contentOrigin").GetString();
        var ticket = new Uri(opened.GetProperty("embedUrl").GetString()!).Fragment["#ticket=".Length..];
        using var session = await guest.PostAsJsonAsync(origin + "/__gamelet/session", new { ticket });
        Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);
        async Task<HttpResponseMessage> IndexAsync()
        {
            var request = new HttpRequestMessage(HttpMethod.Get, origin + "/index.html");
            request.Headers.Add("Cookie", Assert.Single(session.Headers.GetValues("Set-Cookie")).Split(';')[0]);
            return await guest.SendAsync(request);
        }
        Assert.Equal("whole game", await (await IndexAsync()).Content.ReadAsStringAsync());
        people.Accounts.Purchases.Clear();
        Assert.Equal(HttpStatusCode.NotFound, (await IndexAsync()).StatusCode);

        var page = await ReadAsync(guest, $"/api/works/{art}");
        Assert.False(page.GetProperty("edition").GetProperty("allowDownload").GetBoolean());
        await using var scope = people.Services.CreateAsyncScope();
        var work = await scope.ServiceProvider.GetRequiredService<WorkReader>().OpenAsync(new(null, art, false, null), default);
        Assert.True(work.Value!.PreviewOnly);
    }

    [PostgresFact]
    public async Task Lists_link_previews_and_search_engines_show_paid_titles_with_their_price()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Waves");
        var free = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Sand");
        var poem = await PlayableGames.PoemAsync(db, workspace, GameAudience.Public, "Tides",
            new() { Author = "A", Language = "en", Text = "The sea\nturns and turns." });
        Sell(game, "waves");
        Sell(poem, "tides");
        people.Accounts.Offers.Add(new("waves", "Waves", "sale", 500, "usd"));
        people.Accounts.Offers.Add(new("tides", "Tides", "sale", 100, "usd"));
        people.Accounts.Purchases[("waves", "buyer")] = DateTimeOffset.UtcNow;
        using var guest = people.Anonymous();
        using var buyer = people.As("buyer");

        foreach (var (visitor, price) in new[] { (guest, "sale 500 usd"), (buyer, null) })
        {
            var games = await ReadAsync(visitor, "/api/games");
            Assert.Equal(price, Price(Item(games, game)));
            Assert.Null(Price(Item(games, free)));
            var works = await ReadAsync(visitor, "/api/works");
            Assert.Equal(price, Price(Item(works, game)));
            Assert.Null(Price(Item(works, free)));
            Assert.Equal("sale 100 usd", Price(Item(works, poem)));
            Assert.DoesNotContain("turns", works.GetRawText());
        }

        var sitemap = await guest.GetStringAsync("/sitemap.xml");
        Assert.Contains($"<loc>{App}/games/{game}</loc>", sitemap);
        Assert.Contains($"<loc>{App}/poetry/{poem}</loc>", sitemap);
        Assert.Contains("<title>Waves · Ayrport</title>", await guest.GetStringAsync($"/api/pages/titles/{game}"));
        Assert.DoesNotContain("turns", await guest.GetStringAsync($"/api/pages/titles/{poem}"));
    }

    [PostgresFact]
    public async Task A_page_stays_without_its_price_while_Accounts_says_nothing()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Waves");
        Sell(game, "waves");
        people.Accounts.Offers.Add(new CommerceOffer("waves", "", "sale", 500, "usd"));
        using var guest = people.Anonymous();
        Assert.Equal("", Price(await ReadAsync(guest, $"/api/games/{game}")));
        Assert.Equal("", Price(Item(await ReadAsync(guest, "/api/games"), game)));
    }
}
