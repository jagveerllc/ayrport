using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts.Accounts;
using Microsoft.EntityFrameworkCore;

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
            ["WorkDelivery:Enabled"] = "true", ["WorkDelivery:RootDomain"] = "games.example.test",
            ["WorkDelivery:Scheme"] = "https", ["WorkDelivery:AppOrigin"] = "https://app.example.test"
        }, configure: builder => builder.UseTestSubject(subject, claims)));

    private void Sell(Guid title, string resource) => sold[$"Commerce:Resources:{title}"] = resource;

    private async Task<Guid> WorkAsync(AyrportDbContext db, string workspace, string title,
        Func<WorkContents, WorkContents>? change = null, WorkAudience audience = WorkAudience.Public)
    {
        var id = await PlayableWorks.SeedAsync(db, workspace, audience, title: title, change: change);
        var release = db.WorkReleases.Local.Single(r => r.WorkId == id);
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
        var first = await WorkAsync(db, workspace, "Snow");
        var second = await WorkAsync(db, workspace, "Ice");
        Sell(first, "winter-pass");
        Sell(second, "winter-pass");
        people.Accounts.Offers.Add(new("winter-pass", "Winter", "sale", 500, "usd"));
        using var service = people.Anonymous();
        using var guest = people.Anonymous();
        var detail = $"/api/works/{first}";
        Assert.Equal("sale 500 usd", Price(await ReadAsync(guest, detail)));
        Assert.Equal("sale 500 usd", Price(Item(await ReadAsync(guest, "/api/works"), first)));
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

        // The files of the other one are gone.
        var work = db.Works.Local.Single(g => g.Id == second);
        var page = Path.Combine(root, "releases", work.ActiveReleaseId!.Value.ToString("N"), "index.html");
        File.Delete(page);
        Assert.Equal(HttpStatusCode.NotFound, (await service.PostAsJsonAsync(path, request)).StatusCode);
        Assert.Empty((await ReadAsync(guest, detail)).GetProperty("purchase").GetProperty("url").GetString()!);
        Assert.Equal("", Price(Item(await ReadAsync(guest, "/api/works"), first)));
        await File.WriteAllTextAsync(page, "whole game");
        Assert.Equal(HttpStatusCode.NoContent, (await service.PostAsJsonAsync(path, request)).StatusCode);
        work.Audience = WorkAudience.Private;
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await service.PostAsJsonAsync(path, request)).StatusCode);
        Assert.Equal("", Price(await ReadAsync(guest, detail)));
    }

    [PostgresFact]
    public async Task An_operator_offer_needs_the_samples_of_a_sale_and_who_bought_it_before_keeps_it()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await WorkAsync(db, workspace, "Waves", TestVersions.Kind("listen", "music"));
        Sell(id, "waves");
        people.Accounts.Offers.Add(new("waves", "Waves", "sale", 500, "usd"));
        people.Accounts.Purchases[("waves", "buyer")] = DateTimeOffset.UtcNow;
        using var guest = people.Anonymous();
        using var buyer = people.As("buyer");
        var path = $"/api/works/{id}";
        var detail = await ReadAsync(guest, path);
        Assert.Empty(detail.GetProperty("purchase").GetProperty("url").GetString()!);
        Assert.Equal("", Price(Item(await ReadAsync(guest, "/api/works"), id)));
        Assert.Equal(HttpStatusCode.PaymentRequired, (await guest.PostAsync(path + "/launch", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync(path + "/launch", null)).StatusCode);

        // Nor does another version without them go live.
        var poem = await WorkAsync(db, workspace, "Tides", TestVersions.Kind("read", "poem"));
        sold.Clear();
        Sell(poem, "tides");
        using var curator = people.As("curator");
        Guid Next(WorkContents says)
        {
            var next = TestVersions.Release(poem, says);
            db.WorkReleases.Add(next);
            db.ReleaseFiles.AddRange(TestVersions.File(next.Id), TestVersions.File(next.Id, "text.js", "text/javascript", sha256: new string('c', 64)));
            Directory.CreateDirectory(Path.Combine(root, "releases", next.Id.ToString("N")));
            foreach (var file in new[] { "index.html", "text.js" })
                File.WriteAllText(Path.Combine(root, "releases", next.Id.ToString("N"), file), file);
            return next.Id;
        }
        var says = TestVersions.Says("Tides", "1.1.0") with { Action = "read", Categories = ["poem"] };
        var (telling, good) = (Next(says with { Previews = [TestVersions.Excerpt() with { Files = ["sample/index.html", "text.js"] }] }), Next(says with { Version = "1.2.0" }));
        await db.SaveChangesAsync();
        Task<HttpResponseMessage> Activate(Guid release) =>
            curator.PutAsJsonAsync($"/api/workspaces/{workspace}/works/{poem}/active-release", new { releaseId = release });
        using (var refused = await Activate(telling))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains("A preview", await refused.Content.ReadAsStringAsync());
        }
        using var live = await Activate(good);
        Assert.True(live.IsSuccessStatusCode, await live.Content.ReadAsStringAsync());
    }

    [PostgresFact]
    public async Task A_page_shows_what_a_paid_title_is_and_costs_and_only_a_buyer_opens_it()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var work = await WorkAsync(db, workspace, "Waves");
        var picture = await PlayableWorks.PictureAsync(db, work);
        var poem = await WorkAsync(db, workspace, "Tides", TestVersions.Kind("read", "poem"));
        var secret = await WorkAsync(db, workspace, "Draft", audience: WorkAudience.Private);
        Sell(work, "waves");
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
            var page = await ReadAsync(visitor, $"/api/works/{work}");
            Assert.Equal(("Waves", "A test game."), (page.GetProperty("title").GetString(), page.GetProperty("description").GetString()));
            Assert.Contains($"/api/works/{work}/media/{picture}/", page.GetProperty("media").GetRawText());
            Assert.Equal("https://account.example.test/marketplace?product=ayrport&resource=waves",
                page.GetProperty("purchase").GetProperty("url").GetString());
            Assert.Equal(["sale 500 usd", "monthly 200 usd"], Price(page)!.Split(", ").OrderDescending());
            await TeamPeople.AssertProblemAsync(await visitor.PostAsync($"/api/works/{work}/launch", null),
                HttpStatusCode.PaymentRequired, "purchase-required");
            foreach (var path in new[] { "scores", "achievements", "comments", "previews" })
                Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/works/{work}/{path}")).StatusCode);

            Assert.Equal("sale 300 eur", Price(await ReadAsync(visitor, $"/api/works/{poem}")));
            await TeamPeople.AssertProblemAsync(await visitor.PostAsync($"/api/works/{poem}/launch", null),
                HttpStatusCode.PaymentRequired, "purchase-required");
            await TeamPeople.AssertProblemAsync(await visitor.GetAsync($"/api/works/{secret}"), HttpStatusCode.NotFound, "not-found");
        }

        Assert.Null(Price(await ReadAsync(buyer, $"/api/works/{work}")));
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync($"/api/works/{work}/launch", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await buyer.GetAsync($"/api/works/{work}/comments")).StatusCode);
        // A purchase opens that title only, and a refund closes it at once.
        Assert.Equal("sale 300 eur", Price(await ReadAsync(buyer, $"/api/works/{poem}")));
        people.Accounts.Purchases.Clear();
        Assert.NotNull(Price(await ReadAsync(buyer, $"/api/works/{work}")));
        Assert.Equal(HttpStatusCode.PaymentRequired, (await buyer.PostAsync($"/api/works/{work}/launch", null)).StatusCode);

        // Without traffic nobody could open it this month, which the page says next to the price.
        people.Accounts.Publish(workspace, limits: new() { ["monthly_delivery_mb"] = 0 });
        var paused = await ReadAsync(guest, $"/api/works/{work}");
        Assert.Equal("", Price(paused));
        Assert.Equal(JsonValueKind.String, paused.GetProperty("playReturnsAt").ValueKind);
    }

    [PostgresFact]
    public async Task A_refund_closes_the_title_even_for_an_open_session()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var work = await WorkAsync(db, workspace, "Waves");
        Sell(work, "waves");
        people.Accounts.Purchases[("waves", "buyer")] = DateTimeOffset.UtcNow;
        using var guest = people.Anonymous();
        using var buyer = people.As("buyer");
        var launch = $"/api/works/{work}/launch";
        Assert.Equal(HttpStatusCode.PaymentRequired, (await guest.PostAsync(launch, null)).StatusCode);
        using var started = await buyer.PostAsync(launch, null);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var frame = await WorkFrame.OpenAsync(guest, await started.Content.ReadFromJsonAsync<JsonElement>());
        Assert.Equal("whole game", await frame.ReadAsync("index.html"));
        people.Accounts.Purchases.Clear();
        Assert.Equal(HttpStatusCode.NotFound, (await frame.GetAsync("index.html")).StatusCode);
    }

    [PostgresFact]
    public async Task An_operator_offer_cannot_use_a_reserved_creator_resource()
    {
        sold["Commerce:DeliveryCheckKey"] = new string('k', 32);
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var work = await WorkAsync(db, workspace, "Waves");
        var resource = TitleBinding.Resource(work);
        Sell(work, resource);
        people.Accounts.Offers.Add(new(resource, "Waves", "sale", 500, "usd"));
        using var guest = people.Anonymous();
        Assert.Equal("", Price(await ReadAsync(guest, $"/api/works/{work}")));
        Assert.Equal("", Price(Item(await ReadAsync(guest, "/api/works"), work)));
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
        var work = await WorkAsync(db, workspace, "Waves");
        var free = await WorkAsync(db, workspace, "Sand");
        var poem = await WorkAsync(db, workspace, "Tides", TestVersions.Kind("read", "poem"));
        Sell(work, "waves");
        Sell(poem, "tides");
        people.Accounts.Offers.Add(new("waves", "Waves", "sale", 500, "usd"));
        people.Accounts.Offers.Add(new("tides", "Tides", "sale", 100, "usd"));
        people.Accounts.Purchases[("waves", "buyer")] = DateTimeOffset.UtcNow;
        using var guest = people.Anonymous();
        using var buyer = people.As("buyer");
        var slugs = db.Works.Local.ToDictionary(title => title.Id, title => title.Slug);
        string Address(Guid title) => $"{App}/u/{workspace.Replace('_', '-')}/{slugs[title]}";

        foreach (var (visitor, price) in new[] { (guest, "sale 500 usd"), (buyer, null) })
        {
            var works = await ReadAsync(visitor, "/api/works");
            Assert.Equal(price, Price(Item(works, work)));
            Assert.Null(Price(Item(works, free)));
            Assert.Equal("sale 100 usd", Price(Item(works, poem)));
        }

        var sitemap = await guest.GetStringAsync("/sitemap.xml");
        foreach (var title in new[] { work, poem })
            Assert.Contains($"<loc>{Address(title)}</loc>", sitemap);
        Assert.Contains("<title>Waves · Ayrport</title>", await guest.GetStringAsync($"/api/pages/titles/{work}"));
        Assert.Contains(Address(poem), await guest.GetStringAsync($"/api/pages/titles/{poem}"));
    }

    [PostgresFact]
    public async Task A_page_stays_without_its_price_while_Accounts_says_nothing()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var work = await WorkAsync(db, workspace, "Waves");
        Sell(work, "waves");
        people.Accounts.Offers.Add(new CommerceOffer("waves", "", "sale", 500, "usd"));
        using var guest = people.Anonymous();
        Assert.Equal("", Price(await ReadAsync(guest, $"/api/works/{work}")));
        Assert.Equal("", Price(Item(await ReadAsync(guest, "/api/works"), work)));
    }
    [PostgresFact]
    public async Task While_Accounts_is_silent_nobody_opens_a_paid_title_and_its_page_stays()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var work = await WorkAsync(db, workspace, "Waves");
        Sell(work, "waves");
        people.Accounts.Purchases[("waves", "buyer")] = DateTimeOffset.UtcNow;
        using var guest = people.Anonymous();
        using var reader = people.As("reader");
        using var buyer = people.As("buyer");
        var launch = $"/api/works/{work}/launch";
        var frame = await WorkFrame.OpenAsync(guest, await (await buyer.PostAsync(launch, null)).Content.ReadFromJsonAsync<JsonElement>());

        people.Accounts.MarketplaceDown = true;
        Assert.Equal(HttpStatusCode.PaymentRequired, (await guest.PostAsync(launch, null)).StatusCode);
        // Nobody knows who bought it, so who did waits too.
        foreach (var person in new[] { reader, buyer })
            await TeamPeople.AssertProblemAsync(await person.PostAsync(launch, null),
                HttpStatusCode.ServiceUnavailable, "accounts-unavailable");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await frame.GetAsync("index.html")).StatusCode);
        Assert.Equal("", Price(await ReadAsync(guest, $"/api/works/{work}")));
        Assert.Equal("", Price(Item(await ReadAsync(guest, "/api/works"), work)));

        people.Accounts.MarketplaceDown = false;
        Assert.Equal("whole game", await frame.ReadAsync("index.html"));
    }

    [PostgresFact]
    public async Task A_title_that_the_operator_sells_is_never_downloaded_whatever_its_maker_allows()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "curator");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var work = await WorkAsync(db, workspace, "Waves");
        await db.Works.Where(w => w.Id == work).ExecuteUpdateAsync(set => set.SetProperty(w => w.Download, true));
        people.Accounts.Purchases[("waves", "buyer")] = DateTimeOffset.UtcNow;
        var download = $"/api/works/{work}/downloads";
        using (var before = people.Anonymous())
        {
            Assert.True((await ReadAsync(before, $"/api/works/{work}")).GetProperty("download").GetBoolean());
            Assert.Equal(HttpStatusCode.OK, (await before.PostAsync(download, null)).StatusCode);
        }
        Sell(work, "waves");
        foreach (var person in new[] { people.Anonymous(), people.As("buyer") })
        {
            Assert.False((await ReadAsync(person, $"/api/works/{work}")).GetProperty("download").GetBoolean());
            Assert.Equal(HttpStatusCode.NotFound, (await person.PostAsync(download, null)).StatusCode);
        }
    }
}
