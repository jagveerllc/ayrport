using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Api.Storage;
using Ayrport.Application.Access;
using Ayrport.Application.Gamelets;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Contracts.Problems;
using Jagveer.Platform.Runtime.Accounts;
using MediatR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

/// <summary>The API uses the real service transport against synthetic listing and grant responses.</summary>
public sealed partial class CreatorMarketPostgresTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private readonly List<(string Path, JsonElement Body)> calls = [];
    private readonly HashSet<string> bought = [];
    private string state = "new";
    private string? listingVersion;
    private string? approved;
    private string label = "Sail";
    private long amount = 300;
    private string sellerStep = "ready";
    /// <summary>Asks with an API key instead of signing in.</summary>
    private const string KeyHolder = "key";
    /// <summary>A review approves everything at once.</summary>
    private bool reviewed;
    /// <summary>Accounts answers questions but takes no change.</summary>
    private bool lost;
    private bool excerpts = true;
    private bool discovery = true;
    private bool publishing = true;
    private bool deliveryFeature = true;
    private bool closed;
    private bool offline;
    private bool slow;
    private string seller = "owner";
    private bool enabled = true;
    private bool delivery = true;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private Task<TeamPeople> StartAsync() => TeamPeople.CreateAsync((connection, subject, claims) =>
        new AyrportApiFactory(new()
        {
            ["ConnectionStrings:Database"] = connection, ["Storage:Mode"] = "local", ["Storage:Root"] = root,
            ["GameDelivery:Enabled"] = delivery.ToString(), ["GameDelivery:RootDomain"] = "games.example.test",
            ["GameDelivery:Scheme"] = "https", ["GameDelivery:AppOrigin"] = "https://app.example.test",
            ["Stories:Reading"] = "true", ["Stories:Discovery"] = "true", ["Stories:Excerpts"] = excerpts.ToString(),
            ["Features:discovery"] = discovery.ToString(), ["Features:publishing"] = publishing.ToString(),
            ["Features:delivery"] = deliveryFeature.ToString(),
            ["Catalog:EnabledKinds:0"] = "game", ["Catalog:EnabledKinds:1"] = "story",
            ["Catalog:EnabledKinds:2"] = "poem", ["Catalog:EnabledKinds:3"] = "image",
            ["Commerce:DeliveryCheckKey"] = new string('k', 32),
            ["Catalog:EnabledKinds:4"] = "track", ["Commerce:CreatorSales"] = enabled.ToString()
        }, configure: builder =>
        {
            if (subject != KeyHolder) builder.UseTestSubject(subject, claims);
            builder.ConfigureTestServices(s =>
            {
                var transport = new StubAccounts(Reply) { Before = request => slow && request.RequestUri!.AbsolutePath.EndsWith("/quote", StringComparison.Ordinal) ? Task.Delay(-1) : Task.CompletedTask }.Transport;
                s.AddSingleton(transport);
                s.AddSingleton(new Jagveer.Platform.Accounts.Client.CommerceClient(transport, "ayrport"));
                if (meter != null) s.AddSingleton(meter);
            });
        }));

    private HttpResponseMessage Reply(HttpRequestMessage request)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("Bearer service-token", request.Headers.Authorization?.ToString());
        using var stream = request.Content!.ReadAsStream();
        var body = JsonSerializer.Deserialize<JsonElement>(stream);
        var path = request.RequestUri!.AbsolutePath;
        calls.Add((path, body));
        var product = body.GetProperty("product").GetString();
        Assert.Equal("ayrport", product);
        var resource = body.GetProperty("resource").GetString()!;
        Assert.StartsWith("title-", resource);
        if (offline) return new(HttpStatusCode.ServiceUnavailable);
        HttpResponseMessage Json(object value) => StubAccounts.Json(JsonSerializer.Serialize(value));
        if (path == "/v1/commerce/access")
            return Json(new { granted = body.GetProperty("accountSub").GetString() == "buyer" && bought.Contains(resource) });
        if (path == "/v1/commerce/sales")
        {
            var (recent, all) = (new { count = 2, returned = 1, net = 600, share = 212 }, new { count = 5, returned = 1, net = 1500, share = 1012 });
            var sold = new[] { new { kind = "sale", currency = "usd", period = recent, allTime = all } };
            return Json(new { sales = body.GetProperty("accountSub").GetString() == seller ? sold : [] });
        }
        var version = body.GetProperty("version").GetString()!;
        if (path == "/v1/commerce/quote")
        {
            var granted = body.GetProperty("accountSub").GetString() == "buyer" && bought.Contains(resource);
            var offers = new[] { "sale", "tip" }.Where(_ => !closed).Select(kind => new
            {
                id = $"listing-{Guid.NewGuid():N}", product, resource, label, kind, amount, currency = "usd", revision = 2
            });
            if (body.GetProperty("accountSub").GetString() == seller) return Json(new { granted, own = true, offers });
            return Json(new { granted, offers });
        }
        if (path == "/v1/commerce/listings/withdraw") return Json(new { withdrawn = true });
        var shared = body.GetProperty("accountSub").GetString() != seller;
        Assert.True(!shared || body.GetProperty("accountSub").GetString() == "partner");
        var kind = body.GetProperty("kind").GetString();
        if (path == "/v1/commerce/listings")
        {
            if (lost) return new(HttpStatusCode.ServiceUnavailable);
            var action = body.GetProperty("action").GetString();
            if (action == "pause") state = "paused";
            else amount = body.GetProperty("amount").GetInt64();
            if (action == "offer")
            {
                var changed = label != body.GetProperty("label").GetString();
                (listingVersion, label) = (version, body.GetProperty("label").GetString()!);
                if (reviewed) approved = version;
                state = version == approved && (reviewed || !changed) ? "active" : "pending";
            }
            else Assert.True(action is "pause" or "price");
        }
        else Assert.Equal("/v1/commerce/listings/status", path);
        var policy = new CreatorPolicy(1000, 99, 19999, 1000, 21, 14, 1);
        return Json(new { id = state == "new" ? "" : $"listing-{Guid.NewGuid():N}", product, resource, kind,
            state, approved, shared, seller = sellerStep, label, amount, currency = "usd", revision = state == "new" ? 0 : 1,
            version = listingVersion ?? version, fee = 30, policy = JsonSerializer.SerializeToElement(policy, JsonSerializerOptions.Web) });
    }

    private void Approve() => (approved, state) = (listingVersion, "active");

    /// <summary>Saves what a title costs with its other details, as Studio does.</summary>
    private static async Task<HttpResponseMessage> PriceAsync(HttpClient client, string workspace, Guid id, bool paid = true,
        long price = 300, string? title = null)
    {
        var path = $"/api/workspaces/{workspace}/games/{id}";
        var details = JsonNode.Parse(await client.GetStringAsync(path))!.AsObject();
        if (title is not null) details["title"] = title;
        // These keep their content notes in their edition.
        if (PublicationKinds.IsNative(details["kind"]!.GetValue<string>()))
            foreach (var field in new[] { "suitability", "contentNotes" }) details.Remove(field);
        details["paid"] = paid;
        details["price"] = price;
        return await client.PutAsJsonAsync(path, details);
    }

    private static async Task<string> Refused(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString()!;
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode} {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    [PostgresFact]
    public async Task Disabled_launch_service_cannot_offer_a_game_or_story()
    {
        delivery = false;
        await using var people = await StartAsync();
        using var guest = people.Anonymous();
        await using var scope = people.Services.CreateAsyncScope();
        var market = scope.ServiceProvider.GetRequiredService<CreatorMarket>();
        foreach (var kind in new[] { "game", "story" })
        {
            Assert.False(market.CanDeliver(kind));
            var binding = new TitleBinding(Guid.NewGuid(), Guid.NewGuid(), market.Product, true, false, kind);
            Assert.Equal(TitlePrice.Closed, (await market.PriceAsync(binding, null, true, tips: false, default)).Purchase);
        }
        Assert.Empty(calls);
    }

    [PostgresFact]
    public async Task A_paid_draft_goes_to_review_when_it_is_published_and_grants_survive_suspension_but_not_a_refund()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner", ("editor", WorkspaceRole.Member));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, false, "Sail");
        var release = db.Games.Local.Single().ActiveReleaseId!.Value;
        await SeedEntryPointAsync(db, release);
        var listing = $"/api/games/{id}/listing";
        var studio = $"/api/workspaces/{workspace}/games/{id}";
        using var owner = people.As("owner");
        using var editor = people.As("editor");
        using var guest = people.Anonymous();
        using var buyer = people.As("buyer");
        Assert.True((await Read(await owner.GetAsync(studio))).GetProperty("creatorSales").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await PriceAsync(editor, workspace, id)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PriceAsync(owner, workspace, id, price: 0)).StatusCode);
        var draft = await Read(await PriceAsync(owner, workspace, id, price: 50));
        Assert.True(draft.GetProperty("paid").GetBoolean());
        Assert.Equal(50, draft.GetProperty("price").GetInt64());
        Assert.Empty(calls);

        sellerStep = "apply";
        Assert.Equal(HttpStatusCode.NotFound, (await editor.GetAsync(listing)).StatusCode);
        var status = await Read(await owner.GetAsync(listing));
        Assert.Equal("new", status.GetProperty("state").GetString());
        Assert.Equal("apply", status.GetProperty("seller").GetString());
        Assert.Equal(1000, status.GetProperty("policy").GetProperty("basisPoints").GetInt32());
        async Task<HttpResponseMessage> Publish(HttpClient by) => await by.PutAsJsonAsync(studio + "/publication",
            PublicationBody.For(await db.Games.AsNoTracking().SingleAsync()));
        Assert.Contains("Apply as a seller first.", await Refused(await Publish(owner), HttpStatusCode.Conflict));
        sellerStep = "ready";
        Assert.Contains("Choose a price from $0.99 to $199.99.", await Refused(await Publish(owner), HttpStatusCode.BadRequest));
        await Read(await PriceAsync(owner, workspace, id));
        Assert.Equal(HttpStatusCode.Forbidden, (await Publish(editor)).StatusCode);
        // The owner's key and assistant can't sell for them either.
        using var key = people.Host(KeyHolder).ClientFor(await TestKeys.MakeAsync(owner, workspace, AgentScopes.All));
        Assert.Contains("An API key can’t change", await Refused(await PriceAsync(key, workspace, id, price: 400), HttpStatusCode.Forbidden));
        Assert.Contains("its owner does that in Studio", await Refused(await Publish(key), HttpStatusCode.Forbidden));
        await using (var asked = people.Services.CreateAsyncScope())
            await Assert.ThrowsAsync<RuleException>(async () => await asked.ServiceProvider.GetRequiredService<ISender>().Send(
                new SetPublicationCommand("owner", workspace, id, true, GameExpectation.From(await db.Games.AsNoTracking().SingleAsync()),
                    Assisted: true)));
        Assert.False((await db.Games.AsNoTracking().SingleAsync()).IsPublished);
        Assert.DoesNotContain(calls, c => c.Path == "/v1/commerce/listings");

        await Read(await Publish(owner));
        var sent = calls[^1].Body;
        Assert.Equal(("offer", "sale", "game", workspace), (sent.GetProperty("action").GetString(), sent.GetProperty("kind").GetString(),
            sent.GetProperty("artifactType").GetString(), sent.GetProperty("workspaceId").GetString()));
        Assert.Equal((TitleBinding.Resource(id), release.ToString(), 300, 1), (sent.GetProperty("resource").GetString(),
            sent.GetProperty("version").GetString(), sent.GetProperty("amount").GetInt64(), sent.GetProperty("policyRevision").GetInt32()));
        Assert.Equal(ContentRating.General, sent.GetProperty("rating").GetString());
        Assert.Equal("pending", (await Read(await owner.GetAsync(listing))).GetProperty("state").GetString());
        Approve();
        Assert.Equal("active", (await Read(await owner.GetAsync(listing))).GetProperty("state").GetString());
        var game = $"/api/games/{id}";
        var page = await Read(await guest.GetAsync(game));
        Assert.Contains($"resource=title-{id:N}&offer=listing-", page.GetProperty("purchase").GetProperty("url").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("tip").ValueKind);
        await TeamPeople.AssertProblemAsync(await buyer.PostAsync(game + "/launch", null),
            HttpStatusCode.PaymentRequired, "purchase-required");
        bought.Add(TitleBinding.Resource(id));
        var owned = await Read(await buyer.GetAsync(game));
        Assert.Equal(JsonValueKind.Null, owned.GetProperty("purchase").ValueKind);
        closed = true;
        Assert.Equal("", (await Read(await guest.GetAsync(game))).GetProperty("purchase").GetProperty("url").GetString());
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync(game + "/launch", null)).StatusCode);
        bought.Clear();
        Assert.Equal(HttpStatusCode.PaymentRequired, (await buyer.PostAsync(game + "/launch", null)).StatusCode);
        offline = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await buyer.PostAsync(game + "/launch", null)).StatusCode);
        offline = false;
        enabled = false;
        using var disabled = people.As("owner");
        Assert.False((await Read(await disabled.GetAsync(studio))).GetProperty("creatorSales").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await disabled.GetAsync(listing)).StatusCode);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await disabled.PostAsync(game + "/launch", null)).StatusCode);
        offline = true;
        await Read(await owner.PutAsJsonAsync(studio + "/publication", new { published = false }));
        Assert.Equal("/v1/commerce/listings/withdraw", calls[^1].Path);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(game)).StatusCode);
        offline = false;
        await using var scope = people.Services.CreateAsyncScope();
        var market = scope.ServiceProvider.GetRequiredService<CreatorMarket>();
        Assert.True(await market.Bindings.WaitingAsync(id, default));
        var pending = (await market.Bindings.FindAsync([id], default))[id];
        Assert.True(pending.Pending);
        var before = calls.Count;
        var offer = await market.PriceAsync(pending, null, maySell: true, tips: true, default);
        Assert.Equal(TitlePrice.Closed, offer.Purchase);
        Assert.Equal(before, calls.Count);
        await db.Database.ExecuteSqlRawAsync("""UPDATE "CreatorWithdrawals" SET "Ready" = now()""");
        await market.FlushAsync(null, default);
        Assert.Equal("/v1/commerce/listings/withdraw", calls[^1].Path);
        Assert.Equal(release, calls[^1].Body.GetProperty("version").GetGuid());
        Assert.NotEqual(Guid.Empty, calls[^1].Body.GetProperty("receipt").GetGuid());
        Assert.False(await market.Bindings.WaitingAsync(id, default));
    }

    [PostgresFact]
    public async Task A_published_title_can_become_paid_change_its_price_and_its_name_and_become_free_again()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, true, "Sail");
        await SeedEntryPointAsync(db, db.Games.Local.Single().ActiveReleaseId!.Value);
        using var owner = people.As("owner");
        using var buyer = people.As("buyer");
        var launch = $"/api/games/{id}/launch";
        var listing = $"/api/games/{id}/listing";
        string? Sent() => calls.Last(c => c.Path == "/v1/commerce/listings").Body.GetProperty("action").GetString();

        // Nothing closes the free title before Accounts would take its price.
        sellerStep = "review";
        Assert.Contains("still in review", await Refused(await PriceAsync(owner, workspace, id), HttpStatusCode.Conflict));
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync(launch, null)).StatusCode);
        sellerStep = "ready";
        await Read(await PriceAsync(owner, workspace, id));
        Assert.Equal(("offer", "pending"), (Sent(), state));
        Assert.Equal(HttpStatusCode.PaymentRequired, (await buyer.PostAsync(launch, null)).StatusCode);
        Approve();

        await Read(await PriceAsync(owner, workspace, id, price: 450));
        Assert.Equal(("price", "active", 450), (Sent(), state, amount));
        await Read(await owner.PostAsJsonAsync(listing, new { action = "pause" }));
        await Read(await PriceAsync(owner, workspace, id, price: 500));
        Assert.Equal(("price", "paused", 500), (Sent(), state, amount));
        await Read(await owner.PostAsJsonAsync(listing, new { action = "offer" }));
        Assert.Equal(("offer", "active"), (Sent(), state));

        // What it sold is for the owner who gets the money.
        var sold = (await Read(await owner.GetAsync(listing + "/sales?days=7"))).GetProperty("sales")[0];
        Assert.Equal(("sale", 2, 1012), (sold.GetProperty("kind").GetString(), sold.GetProperty("period").GetProperty("count").GetInt32(),
            sold.GetProperty("allTime").GetProperty("share").GetInt32()));
        Assert.Equal((workspace, 7), (calls[^1].Body.GetProperty("workspaceId").GetString(), calls[^1].Body.GetProperty("days").GetInt32()));
        people.Accounts.Join(workspace, "partner", WorkspaceRole.Owner);
        people.Accounts.Join(workspace, "helper", WorkspaceRole.Admin);
        using var partner = people.As("partner");
        using var helper = people.As("helper");
        Assert.Empty((await Read(await partner.GetAsync(listing + "/sales"))).GetProperty("sales").EnumerateArray());
        foreach (var other in new[] { helper, buyer })
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(listing + "/sales")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync(listing + "/sales?days=31")).StatusCode);

        await Read(await PriceAsync(owner, workspace, id, price: 500, title: "Sail on"));
        Assert.Contains(calls, c => c.Path == "/v1/commerce/listings/withdraw");
        Assert.Equal(("offer", "pending", "Sail on"), (Sent(), state, label));

        var withdrawals = calls.Count(c => c.Path == "/v1/commerce/listings/withdraw");
        await Read(await PriceAsync(owner, workspace, id, paid: false, price: 0));
        Assert.Equal(withdrawals + 1, calls.Count(c => c.Path == "/v1/commerce/listings/withdraw"));
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync(launch, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync(listing, new { action = "offer" })).StatusCode);

        // The price is saved and the title is locked even when Accounts stops answering in between.
        await Read(await PriceAsync(owner, workspace, id, paid: false, price: 200));
        Assert.Equal("tip", calls[^1].Body.GetProperty("kind").GetString());
        lost = true;
        await Read(await PriceAsync(owner, workspace, id, price: 600));
        lost = false;
        Assert.Equal(HttpStatusCode.PaymentRequired, (await buyer.PostAsync(launch, null)).StatusCode);
        await Read(await owner.PostAsJsonAsync(listing, new { action = "offer" }));
        Assert.Equal(("offer", 600), (Sent(), amount));
    }

    [PostgresFact]
    public async Task A_new_content_rating_sends_a_title_on_sale_back_to_review()
    {
        await using var people = await StartAsync();
        await using var db = people.Db();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Sail");
        var game = db.Games.Local.Single(g => g.Id == id);
        game.CreatorProduct = "ayrport";
        await db.SaveChangesAsync();
        using var owner = people.As("owner");
        await using var scope = people.Services.CreateAsyncScope();
        var market = scope.ServiceProvider.GetRequiredService<CreatorMarket>();
        game.LiveDescription = "Another description";
        await db.SaveChangesAsync();
        Assert.False(await market.Bindings.WaitingAsync(id, default));
        (game.LiveSuitability, game.LiveContentNotes) = (ContentRating.Mature, "Violence");
        await db.SaveChangesAsync();
        Assert.True(await market.Bindings.WaitingAsync(id, default));
    }

    [PostgresFact]
    public async Task Free_gamelets_and_excerpts_only_serve_their_own_inventory_even_with_a_parent_cookie_path()
    {
        await using var people = await StartAsync();
        await using var db = people.Db();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        using var guest = people.Anonymous();
        using var owner = people.As("owner");
        foreach (var story in new[] { false, true })
        {
            var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Sail",
                story: story ? new() { Author = "Author", Language = "en", Minutes = 5 } : null);
            var parent = db.Games.Local.Single(g => g.Id == id);
            var release = parent.ActiveReleaseId!.Value;
            var now = DateTimeOffset.UtcNow;
            var slot = new GameletRecord { Id = Guid.NewGuid(), GameId = id, Slug = "tide", Slot = 1,
                CreatedAt = now, StateToken = Guid.NewGuid() };
            var declaration = ReleaseGameletRecord.From(release, story
                ? new GameletDeclaration("tide", "Tide", "", 30, null, RouteId: "start")
                : new GameletDeclaration("tide", "Tide", "Ride a wave", 30, null), 0);
            var revision = new GameletRevisionRecord { Id = Guid.NewGuid(), GameletId = slot.Id, Title = "Tide",
                Objective = declaration.Objective, DurationSeconds = 30, Sha256 = declaration.Sha256,
                ReleaseId = story ? release : null, CreatedAt = now };
            db.AddRange(slot, declaration, revision);
            await db.SaveChangesAsync();
            slot.ActiveRevisionId = revision.Id;
            await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.BadRequest, (await PriceAsync(owner, workspace, id)).StatusCode);
            var sub = story ? "excerpts" : "gamelets";
            var sample = $"{sub}/tide/index.html";
            var folder = Path.Combine(root, "releases", release.ToString("N"));
            Directory.CreateDirectory(Path.Combine(folder, sub, "tide"));
            foreach (var (path, content) in new[] { (sample, "free demo"), ("secret.js", "paid file") })
            {
                db.ReleaseFiles.Add(new ReleaseFileRecord { ReleaseId = release, Path = path, Bytes = content.Length,
                    Sha256 = new string('b', 64) });
                await File.WriteAllTextAsync(Path.Combine(folder, path), content);
            }
            await File.WriteAllTextAsync(Path.Combine(folder, "index.html"), "paid story");
            await db.SaveChangesAsync();
            reviewed = true;
            await Read(await PriceAsync(owner, workspace, id));
            var title = $"/api/{(story ? "stories" : "games")}/{id}";
            var clips = title + "/" + sub;
            var card = Assert.Single((await Read(await guest.GetAsync(clips))).EnumerateArray());
            Assert.Equal(slot.Id, card.GetProperty("gameletId").GetGuid());
            Assert.Equal(JsonValueKind.Object, card.GetProperty("purchase").ValueKind);
            Assert.Equal(HttpStatusCode.PaymentRequired, (await guest.PostAsync(title + "/launch", null)).StatusCode);
            var launch = await Read(await guest.PostAsJsonAsync($"{clips}/{slot.Id}/launch", new { revisionId = revision.Id }));
            var origin = launch.GetProperty("contentOrigin").GetString();
            var ticket = new Uri(launch.GetProperty("embedUrl").GetString()!).Fragment["#ticket=".Length..];
            using var session = await guest.PostAsJsonAsync(origin + "/__gamelet/session", new { ticket });
            Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);
            var cookie = Assert.Single(session.Headers.GetValues("Set-Cookie")).Split(';')[0];
            Task<HttpResponseMessage> FileRequest(string path)
            {
                var request = new HttpRequestMessage(HttpMethod.Get, origin + "/" + path);
                request.Headers.Add("Cookie", cookie);
                return guest.SendAsync(request);
            }
            Assert.Equal("free demo", await (await FileRequest("index.html")).Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.NotFound, (await FileRequest("secret.js")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await FileRequest(sample)).StatusCode);
            if (story)
            {
                File.Delete(Path.Combine(folder, sample));
                var missingSample = await Read(await guest.GetAsync(title));
                Assert.Equal("",missingSample.GetProperty("purchase").GetProperty("url").GetString());
                await File.WriteAllTextAsync(Path.Combine(folder, sample), "free demo");
                excerpts = false;
                var replica = people.Host("buyer");
                using var reader = replica.CreateClient();
                var before = calls.Count;
                Assert.Equal(HttpStatusCode.NotFound,
                    (await reader.PostAsJsonAsync($"{clips}/{slot.Id}/launch", new { revisionId = revision.Id })).StatusCode);
                var feed = await Read(await reader.GetAsync("/api/explore?kinds=story"));
                Assert.Empty(feed.GetProperty("items").EnumerateArray());
                var unavailable = await Read(await reader.GetAsync(title));
                Assert.Equal("", unavailable.GetProperty("purchase").GetProperty("url").GetString());
                bought.Add(TitleBinding.Resource(id));
                var owned = await Read(await reader.GetAsync(title));
                Assert.Equal(JsonValueKind.Null, owned.GetProperty("purchase").ValueKind);
                Assert.DoesNotContain(calls.Skip(before), c => c.Path == "/v1/commerce/quote");
                await using var restart = replica.Services.CreateAsyncScope();
                var disabledMarket = restart.ServiceProvider.GetRequiredService<CreatorMarket>();
                await disabledMarket.WithdrawDisabledAsync(default);
                Assert.True(await disabledMarket.Bindings.WaitingAsync(id, default));
                await disabledMarket.FlushAsync(null, default);
                Assert.False(await disabledMarket.Bindings.WaitingAsync(id, default));
                excerpts = true;

                // Simulate losing the connection as soon as the store commits. The outbox
                // must already exist even though the application handler never ran.
                var retired = await new GameletStudioStore(db).SaveAsync(new("owner", workspace, id,
                    GameletChange.Retire, slot.Id, StateToken: slot.StateToken, Story: true), now, default);
                Assert.Equal(GameletResult.Ok, retired.Result);
            }
            else
                await db.Games.Where(g => g.Id == id).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, now));
            Assert.Equal(HttpStatusCode.NotFound, (await FileRequest("index.html")).StatusCode);
            if (!story) Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(clips)).StatusCode);
            await using var scope = people.Services.CreateAsyncScope();
            var withdrawals = scope.ServiceProvider.GetRequiredService<CreatorMarket>();
            Assert.True(await withdrawals.Bindings.WaitingAsync(id, default));
            await withdrawals.FlushAsync(null, default);
            Assert.False(await withdrawals.Bindings.WaitingAsync(id, default));
        }
    }

    [PostgresFact]
    public async Task Disabled_instance_features_keep_owner_status_and_pause_but_close_new_sales()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, true, "Sail");
        var release = db.Games.Local.Single().ActiveReleaseId!.Value;
        await SeedEntryPointAsync(db, release);
        using var owner = people.As("owner");
        var game = $"/api/games/{id}";
        var listing = game + "/listing";
        reviewed = true;
        await Read(await PriceAsync(owner, workspace, id));
        foreach (var disabled in new[] { "discovery", "publishing", "delivery" })
        {
            state = "active";
            discovery = disabled != "discovery";
            publishing = disabled != "publishing";
            deliveryFeature = disabled != "delivery";
            using var restricted = people.As("owner");
            using var buyer = people.As("buyer");
            var before = calls.Count;
            if (deliveryFeature)
            {
                var page = await Read(await buyer.GetAsync(game));
                Assert.Equal("", page.GetProperty("purchase").GetProperty("url").GetString());
            }
            else Assert.Equal(HttpStatusCode.NotFound, (await buyer.GetAsync(game)).StatusCode);
            Assert.DoesNotContain(calls.Skip(before), c => c.Path == "/v1/commerce/quote");
            var status = await Read(await restricted.GetAsync(listing));
            Assert.Equal("active", status.GetProperty("state").GetString());
            Assert.Equal(HttpStatusCode.NotFound, (await buyer.PostAsJsonAsync(listing, new { action = "pause" })).StatusCode);
            var result = await Read(await restricted.PostAsJsonAsync(listing, new { action = "pause" }));
            Assert.Equal("paused", result.GetProperty("state").GetString());
            Assert.Equal(HttpStatusCode.NotFound,
                (await restricted.PostAsJsonAsync(listing, new { action = "offer" })).StatusCode);
        }
    }

    [PostgresFact]
    public async Task Native_samples_join_explore_without_exposing_paid_words_images_audio_or_lyrics()
    {
        await using var people = await StartAsync();
        await using var db = people.Db();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        using var guest = people.Anonymous();
        using var buyer = people.As("buyer");
        using var owner = people.As("owner");
        var input = new EditionInput();
        var poem = await PlayableGames.PoemAsync(db, workspace, GameAudience.Public, "Sail",
            input with { Text = "Wave\nSecret verse", Excerpt = "Wave" });
        var (audio, clip, cover, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var music = input with { AudioId = audio, ClipAudioId = clip, Lyrics = "Secret lyrics" };
        var song = await PlayableGames.WorkAsync(db, workspace, GameAudience.Public, "track", "Sail",
            NativeEdition.Create(music, [], (60, [11, 33]), (10, 5)));
        db.AudioAssets.Add(new AudioAsset { Id = audio, ClipAudioId = clip, Bytes = 10, ClipBytes = 4,
            DurationSeconds = 60, ClipStartSeconds = 10, ClipDurationSeconds = 5, Format = "mp3", Status = "Ready",
            GameId = song, CreatedAt = DateTimeOffset.UtcNow });
        async Task Store(string path, string content)
        {
            var file = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, content);
        }
        await Store($"audio/{audio:N}/stream.mp3", "full music");
        await Store($"audio/{clip:N}/stream.mp3", "clip");
        var images = new NativeImage[] { new(cover, "Wave", null), new(other, "Secret image", null) };
        var art = await PlayableGames.WorkAsync(db, workspace, GameAudience.Public, "image", "Sail",
            NativeEdition.Create(input with { AllowDownload = true }, images));
        foreach (var image in images)
        {
            db.GameMedia.Add(new GameMediaRecord { Id = image.Id, GameId = art, AltText = image.AltText,
                Kind = GameMediaKind.Screenshot, SourceFormat = ImageFormat.Png, Status = GameMediaStatus.Ready,
                CreatedBySubject = "owner", SourceSha256 = new string('a', 64), CreatedAt = DateTimeOffset.UtcNow });
            foreach (var name in GameMediaKeys.RenditionNames)
            {
                db.GameMediaRenditions.Add(new GameMediaRenditionRecord { MediaId = image.Id, Name = name,
                    Width = 80, Height = 80, Bytes = image.AltText.Length, Sha256 = new string('c', 64) });
                await Store(GameMediaKeys.Rendition(image.Id, name), image.AltText);
            }
        }
        await db.SaveChangesAsync();
        reviewed = true;
        foreach (var id in new[] { poem, song, art }) await Read(await PriceAsync(owner, workspace, id));

        var feed = await Read(await guest.GetAsync("/api/explore"));
        var cards = feed.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(3, cards.Length);
        Assert.All(cards, card => Assert.Equal(JsonValueKind.Object, card.GetProperty("purchase").ValueKind));
        Assert.Equal(5, cards.Single(c => c.GetProperty("gameId").GetGuid() == song).GetProperty("durationSeconds").GetInt32());
        await using var scope = people.Services.CreateAsyncScope();
        var reports = scope.ServiceProvider.GetRequiredService<IReportableContent>();
        var report = await reports.CopyAsync("title", poem.ToString(), "buyer", default);
        Assert.Contains("Wave", report!.Text);
        Assert.DoesNotContain("Secret", report.Text);
        Assert.Single((await reports.CopyAsync("title", art.ToString(), "buyer", default))!.Images);
        foreach (var path in new[] { "/api/works", "/api/explore", $"/api/works/{art}", $"/api/works/{poem}",
            $"/api/works/{song}", $"/api/pages/titles/{poem}", $"/api/pages/titles/{art}",
            $"/api/pages/titles/{poem}/preview", $"/api/pages/titles/{song}/preview", $"/api/pages/titles/{art}/preview" })
        {
            var response = await guest.GetStringAsync(path);
            Assert.DoesNotContain("Secret", response);
            Assert.DoesNotContain(other.ToString(), response);
            Assert.DoesNotContain(audio.ToString(), response);
        }
        var imagePath = $"/api/works/{art}/images";
        Assert.Equal("Wave", await guest.GetStringAsync($"{imagePath}/{cover}/full?download=true"));
        var sound = $"/api/works/{song}/audio";
        Assert.Equal("clip", await guest.GetStringAsync($"{sound}/{clip}"));
        foreach (var path in new[] { $"{imagePath}/{other}/preview", $"{imagePath}/{other}/full",
            $"/api/games/{art}/media/{other}/full", $"{sound}/{audio}", $"{sound}/{audio}?preview=true" })
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, path);
            req.Headers.Range = new(0, 1);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.SendAsync(req)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.SendAsync(new HttpRequestMessage(HttpMethod.Head, path))).StatusCode);
        }
        bought.Add(TitleBinding.Resource(song));
        Assert.Equal("full music", await buyer.GetStringAsync($"{sound}/{audio}"));
        Assert.Contains("Secret lyrics", await buyer.GetStringAsync($"/api/works/{song}"));
        Assert.DoesNotContain("Secret verse", await buyer.GetStringAsync($"/api/works/{poem}"));
        bought.Add(TitleBinding.Resource(poem));
        bought.Add(TitleBinding.Resource(art));
        Assert.Contains("Secret verse", (await reports.CopyAsync("title", poem.ToString(), "buyer", default))!.Text);
        Assert.Contains("Secret verse", await buyer.GetStringAsync($"/api/works/{poem}"));
        Assert.Equal("Secret image", await buyer.GetStringAsync($"{imagePath}/{other}/full"));
        bought.Clear();
        Assert.Equal(HttpStatusCode.NotFound, (await buyer.GetAsync($"{sound}/{audio}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await buyer.GetAsync($"{imagePath}/{other}/full")).StatusCode);

        // A free clip and cover must not advertise full works that storage can no longer serve.
        File.Delete(Path.Combine(root, $"audio/{audio:N}/stream.mp3"));
        File.Delete(Path.Combine(root, GameMediaKeys.Rendition(other, "full")));
        foreach (var id in new[] { song, art })
        {
            var unavailable = await Read(await guest.GetAsync($"/api/works/{id}"));
            Assert.Equal("", unavailable.GetProperty("purchase").GetProperty("url").GetString());
        }
        Assert.Equal("clip", await guest.GetStringAsync($"{sound}/{clip}"));
        Assert.Equal("Wave", await guest.GetStringAsync($"{imagePath}/{cover}/full?download=true"));
    }

    [Fact]
    public void A_sale_requires_an_actual_sample_without_the_complete_work()
    {
        var input = new EditionInput { AudioId = Guid.NewGuid() };
        Assert.NotNull(NativeEdition.Create(input, [], (30, [])).SaleIssue("track"));
        Assert.NotNull(NativeEdition.Create(input with { ClipAudioId = Guid.NewGuid() }, [], (30, []), (0, 30)).SaleIssue("track"));
        var image = new NativeImage(Guid.NewGuid(), "Caption", null);
        Assert.NotNull(NativeEdition.Create(input, [image]).SaleIssue("image"));
        Assert.NotNull(NativeEdition.Create(input with { CoverIndex = 1 }, [image, image]).SaleIssue("image"));
        var poem = NativeEdition.Create(input with { Text = "Whole poem\n", Excerpt = "Whole poem" }, []);
        Assert.NotNull(poem.SaleIssue("poem"));
        Assert.Null(poem.Unbought(byCreator: true).Excerpt);
    }
}
