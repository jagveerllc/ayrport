using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts.Accounts;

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
            ["Catalog:EnabledKinds:0"] = "game"
        }, configure: builder => builder.UseTestSubject(subject, claims)));

    private void Sell(Guid title, string resource) => sold[$"Commerce:Resources:{title}"] = resource;

    private async Task<Guid> ArtifactAsync(AyrportDbContext db, string workspace, string title,
        ArtifactProfile? profile = null, GameAudience audience = GameAudience.Public)
    {
        var id = await PlayableGames.SeedAsync(db, workspace, audience, title: title);
        var release = db.GameReleases.Local.Single(r => r.GameId == id);
        release.ArtifactJson = (profile ?? new ArtifactProfile("play", ["game"], [], [], [])).ToJson();
        await db.SaveChangesAsync();
        await PlayableGames.StoreManifestAsync(db, root, release.Id);
        var folder = Directory.CreateDirectory(Path.Combine(root, "releases", release.Id.ToString("N")));
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "index.html"), "whole game");
        return id;
    }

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
    public async Task An_operator_checkout_rechecks_every_title_in_the_configured_resource()
    {
        sold["Commerce:CreatorSales"] = "false";
        sold["Commerce:DeliveryCheckKey"] = new string('k', 32);
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var first = await ArtifactAsync(db, workspace, "Snow");
        var second = await ArtifactAsync(db, workspace, "Ice");
        Sell(first, "winter-pass");
        Sell(second, "winter-pass");
        people.Accounts.Offers.Add(new("winter-pass", "Winter", "sale", 500, "usd"));
        using var service = people.Anonymous();
        using var guest = people.Anonymous();
        var detail = $"/api/games/{first}";
        Assert.Equal("sale 500 usd", Price(await ReadAsync(guest, detail)));
        Assert.Equal("sale 500 usd", Price(Item(await ReadAsync(guest, "/api/games"), first)));
        const string path = "/api/commerce/delivery-check";
        var request = new { id = Guid.NewGuid().ToString("N"), product = "ayrport", resource = "winter-pass",
            version = "operator-v1", kind = "sale", subject = "buyer" };
        Assert.Equal(HttpStatusCode.NotFound, (await service.PostAsJsonAsync(path, request)).StatusCode);
        service.DefaultRequestHeaders.Add("X-Delivery-Key", sold["Commerce:DeliveryCheckKey"]);
        using var answer = await service.PostAsJsonAsync(path, request);
        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        Assert.Equal(request.id, answer.Headers.GetValues("X-Delivery-Check").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await service.PostAsJsonAsync(path, request with { kind = "tip" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await service.PostAsJsonAsync(path, request with { resource = "other" })).StatusCode);

        var game = db.Games.Local.Single(g => g.Id == second);
        var changed = db.GameReleases.Local.Single(release => release.Id == game.ActiveReleaseId);
        var playable = changed.ArtifactJson;
        changed.ArtifactJson = new ArtifactProfile("listen", ["music"], [], [], []).ToJson();
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await service.PostAsJsonAsync(path, request)).StatusCode);
        Assert.Empty((await ReadAsync(guest, detail)).GetProperty("purchase").GetProperty("url").GetString()!);
        Assert.Equal("", Price(Item(await ReadAsync(guest, "/api/games"), first)));
        Assert.Equal("", Price(Item(await ReadAsync(guest, "/api/works"), first)));
        changed.ArtifactJson = playable;
        game.Audience = GameAudience.Private;
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await service.PostAsJsonAsync(path, request)).StatusCode);
        Assert.Equal("", Price(await ReadAsync(guest, detail)));
    }

    [PostgresFact]
    public async Task An_operator_offer_needs_an_eligible_artifact_but_a_missing_sample_does_not_revoke_access()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await ArtifactAsync(db, workspace, "Waves", new ArtifactProfile("listen", ["music"], [], [], []));
        Sell(id, "waves");
        people.Accounts.Offers.Add(new("waves", "Waves", "sale", 500, "usd"));
        people.Accounts.Purchases[("waves", "buyer")] = DateTimeOffset.UtcNow;
        using var guest = people.Anonymous();
        using var buyer = people.As("buyer");
        var path = $"/api/games/{id}";
        var detail = await ReadAsync(guest, path);
        Assert.Empty(detail.GetProperty("purchase").GetProperty("url").GetString()!);
        Assert.Equal("", Price(Item(await ReadAsync(guest, "/api/games"), id)));
        Assert.Equal(HttpStatusCode.PaymentRequired, (await guest.PostAsync(path + "/launch", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync(path + "/launch", null)).StatusCode);
    }

    [PostgresFact]
    public async Task A_page_shows_what_a_paid_title_is_and_costs_and_only_a_buyer_opens_it()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await ArtifactAsync(db, workspace, "Waves");
        var picture = await PlayableGames.PictureAsync(db, game);
        var poem = await ArtifactAsync(db, workspace, "Tides", new ArtifactProfile("read", ["poem"], [], [], []));
        var secret = await ArtifactAsync(db, workspace, "Draft", audience: GameAudience.Private);
        Sell(game, "waves");
        Sell(poem, "tides");
        Sell(secret, "draft");
        people.Accounts.Offers.Add(new("waves", "Waves", "sale", 500, "usd"));
        people.Accounts.Offers.Add(new("waves", "Waves, each month", "monthly", 200, "usd"));
        people.Accounts.Offers.Add(new("tides", "Tides", "sale", 300, "eur"));
        people.Accounts.Purchases[("waves", "buyer")] = DateTimeOffset.UtcNow;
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

            Assert.Equal("sale 300 eur", Price(await ReadAsync(visitor, $"/api/games/{poem}")));
            await TeamPeople.AssertProblemAsync(await visitor.PostAsync($"/api/games/{poem}/launch", null),
                HttpStatusCode.PaymentRequired, "purchase-required");
            await TeamPeople.AssertProblemAsync(await visitor.GetAsync($"/api/games/{secret}"), HttpStatusCode.NotFound, "not-found");
        }

        Assert.Null(Price(await ReadAsync(buyer, $"/api/games/{game}")));
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync($"/api/games/{game}/launch", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await buyer.GetAsync($"/api/games/{game}/comments")).StatusCode);
        // A purchase opens that title only, and a refund closes it at once.
        Assert.Equal("sale 300 eur", Price(await ReadAsync(buyer, $"/api/games/{poem}")));
        people.Accounts.Purchases.Clear();
        Assert.NotNull(Price(await ReadAsync(buyer, $"/api/games/{game}")));
        Assert.Equal(HttpStatusCode.PaymentRequired, (await buyer.PostAsync($"/api/games/{game}/launch", null)).StatusCode);

        // Without traffic nobody could open it this month, which the page says next to the price.
        people.Accounts.Publish(workspace, limits: new() { ["monthly_delivery_mb"] = 0 });
        var paused = await ReadAsync(guest, $"/api/games/{game}");
        Assert.Equal("", Price(paused));
        Assert.Equal(JsonValueKind.String, paused.GetProperty("playReturnsAt").ValueKind);
    }

    [PostgresFact]
    public async Task A_refund_closes_the_artifact_even_for_an_open_session()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await ArtifactAsync(db, workspace, "Waves");
        Sell(game, "waves");
        people.Accounts.Purchases[("waves", "buyer")] = DateTimeOffset.UtcNow;
        using var guest = people.Anonymous();
        using var buyer = people.As("buyer");
        var launch = $"/api/games/{game}/launch";
        Assert.Equal(HttpStatusCode.PaymentRequired, (await guest.PostAsync(launch, null)).StatusCode);
        using var started = await buyer.PostAsync(launch, null);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var opened = await started.Content.ReadFromJsonAsync<JsonElement>();
        var origin = opened.GetProperty("contentOrigin").GetString();
        var ticket = new Uri(opened.GetProperty("embedUrl").GetString()!).Fragment["#ticket=".Length..];
        using var session = await guest.PostAsJsonAsync(origin + "/__session", new { ticket });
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
    }

    [PostgresFact]
    public async Task An_operator_offer_cannot_use_a_reserved_creator_resource()
    {
        sold["Commerce:DeliveryCheckKey"] = new string('k', 32);
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await ArtifactAsync(db, workspace, "Waves");
        var resource = TitleBinding.Resource(game);
        Sell(game, resource);
        people.Accounts.Offers.Add(new(resource, "Waves", "sale", 500, "usd"));
        using var guest = people.Anonymous();
        Assert.Equal("", Price(await ReadAsync(guest, $"/api/games/{game}")));
        Assert.Equal("", Price(Item(await ReadAsync(guest, "/api/games"), game)));
        guest.DefaultRequestHeaders.Add("X-Delivery-Key", sold["Commerce:DeliveryCheckKey"]);
        var request = new { id = Guid.NewGuid().ToString("N"), product = "ayrport", resource,
            version = "operator-v1", kind = "sale", subject = "buyer" };
        Assert.Equal(HttpStatusCode.NotFound,
            (await guest.PostAsJsonAsync("/api/commerce/delivery-check", request)).StatusCode);
    }

    [PostgresFact]
    public async Task Lists_link_previews_and_search_engines_show_paid_titles_with_their_price()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await ArtifactAsync(db, workspace, "Waves");
        var free = await ArtifactAsync(db, workspace, "Sand");
        var poem = await ArtifactAsync(db, workspace, "Tides", new ArtifactProfile("read", ["poem"], [], [], []));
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
        }

        var sitemap = await guest.GetStringAsync("/sitemap.xml");
        Assert.Contains($"<loc>{App}/artifacts/{game}</loc>", sitemap);
        Assert.Contains($"<loc>{App}/artifacts/{poem}</loc>", sitemap);
        Assert.Contains("<title>Waves · Ayrport</title>", await guest.GetStringAsync($"/api/pages/titles/{game}"));
        Assert.Contains($"/artifacts/{poem}", await guest.GetStringAsync($"/api/pages/titles/{poem}"));
    }

    [PostgresFact]
    public async Task A_page_stays_without_its_price_while_Accounts_says_nothing()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var game = await ArtifactAsync(db, workspace, "Waves");
        Sell(game, "waves");
        people.Accounts.Offers.Add(new CommerceOffer("waves", "", "sale", 500, "usd"));
        using var guest = people.Anonymous();
        Assert.Equal("", Price(await ReadAsync(guest, $"/api/games/{game}")));
        Assert.Equal("", Price(Item(await ReadAsync(guest, "/api/games"), game)));
    }
}
