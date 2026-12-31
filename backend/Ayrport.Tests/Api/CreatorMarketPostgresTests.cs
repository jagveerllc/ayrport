using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Application.Access;
using Ayrport.Application.Gamelets;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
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
            ["Features:discovery"] = discovery.ToString(), ["Features:publishing"] = publishing.ToString(),
            ["Features:delivery"] = deliveryFeature.ToString(),
            ["Commerce:DeliveryCheckKey"] = new string('k', 32),
            ["Commerce:CreatorSales"] = enabled.ToString()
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
        long price = 300, string? title = null, string? audience = null)
    {
        var path = $"/api/workspaces/{workspace}/games/{id}";
        var details = JsonNode.Parse(await client.GetStringAsync(path))!.AsObject();
        if (title is not null) details["title"] = title;
        if (audience is not null) details["audience"] = audience;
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
    public async Task Disabled_launch_service_cannot_offer_a_release()
    {
        delivery = false;
        await using var people = await StartAsync();
        using var guest = people.Anonymous();
        await using var scope = people.Services.CreateAsyncScope();
        var market = scope.ServiceProvider.GetRequiredService<CreatorMarket>();
        Assert.False(market.CanDeliver(PublicationKinds.Game));
        var binding = new TitleBinding(Guid.NewGuid(), Guid.NewGuid(), market.Product, true, false, PublicationKinds.Game);
        Assert.Equal(TitlePrice.Closed, (await market.PriceAsync(binding, null, true, tips: false, default)).Purchase);
        Assert.Empty(calls);
    }

    [PostgresFact]
    public async Task A_title_for_people_with_the_link_opens_to_everyone_and_gets_a_price_in_one_step()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Unlisted, true, "Sail");
        await SeedEntryPointAsync(db, db.Games.Local.Single().ActiveReleaseId!.Value);
        using var owner = people.As("owner");
        Assert.Contains("open to everyone", await Refused(await PriceAsync(owner, workspace, id), HttpStatusCode.BadRequest));
        var saved = await Read(await PriceAsync(owner, workspace, id, audience: "Public"));
        Assert.Equal(("Public", 300), (saved.GetProperty("audience").GetString(), saved.GetProperty("price").GetInt64()));
        Assert.Equal("pending", (await Read(await owner.GetAsync($"/api/games/{id}/listing"))).GetProperty("state").GetString());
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

    private async Task SeedPreviewFilesAsync(AyrportDbContext db, GameReleaseRecord release, ArtifactProfile profile)
    {
        var folder = Path.Combine(root, release.StorageKey);
        var files = new List<ProcessedFile>();
        async Task Store(string path, string content)
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            var file = new ProcessedFile(path, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
            files.Add(file);
            if (path == "index.html")
            {
                var entry = db.ReleaseFiles.Local.Single(f => f.ReleaseId == release.Id && f.Path == path);
                entry.Bytes = file.Bytes;
                entry.Sha256 = file.Sha256;
            }
            else db.ReleaseFiles.Add(new ReleaseFileRecord
            {
                ReleaseId = release.Id, Path = path, Bytes = file.Bytes, Sha256 = file.Sha256
            });
            var target = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllBytesAsync(target, bytes);
        }

        await Store("index.html", "<article>Private page</article>");
        await Store(GamePackageManifest.FileName, profile.ToJson());
        await Store("private.js", "/* Private file */");
        await Store("previews/tide/index.html", "<article>Free demo</article>");
        if (profile.Action == "listen")
        {
            await Store("recording.mp3", "Private recording");
            await Store("previews/tide/sample.mp3", "Free clip");
        }
        if (profile.Action == "view")
        {
            await Store("cover.png", "Free cover");
            await Store("previews/tide/cover.png", "Free cover");
            await Store("second.png", "Private illustration");
        }
        var package = new ProcessedPackage("index.html", release.Sha256, files, files.Sum(f => f.Bytes));
        var declaration = Assert.Single(new PackageDeclarations(profile).Samples);
        db.Set<ReleaseGameletRecord>().Add(ReleaseGameletRecord.From(release.Id, declaration, 0, package));
        await db.SaveChangesAsync();
    }

    [PostgresTheory]
    [InlineData("play", "game", "challenge")]
    [InlineData("read", "story", "continue")]
    [InlineData("read", "poem", "view")]
    [InlineData("listen", "music", "clip")]
    [InlineData("view", "graphics", "view")]
    public async Task Paid_release_previews_are_free_but_serve_only_reviewed_files(string action, string category, string mode)
    {
        await using var people = await StartAsync();
        await using var db = people.Db();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        using var guest = people.Anonymous();
        using var buyer = people.As("buyer");
        using var owner = people.As("owner");
        var profile = new ArtifactProfile(action, [category], [], mode == "continue" ? ["start", "end"] : [],
            [new("tide", mode, "Tide", 15, Objective: mode == "challenge" ? "Ride a wave" : null,
                RouteId: mode == "continue" ? "start" : null)]);
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "Sail", profile: profile);
        var release = db.GameReleases.Local.Single();
        await SeedPreviewFilesAsync(db, release, profile);
        var studio = $"/api/workspaces/{workspace}/games/{id}/gamelets";
        var draft = await Read(await owner.PostAsJsonAsync(studio, new GameletDraft("project", release.Id, "tide")));
        var slot = draft.GetProperty("id").GetGuid();
        var revision = Assert.Single(draft.GetProperty("revisions").EnumerateArray());
        var revisionId = revision.GetProperty("id").GetGuid();
        // A complete preview inventory still needs a review for this release.
        Assert.Equal(HttpStatusCode.BadRequest, (await PriceAsync(owner, workspace, id)).StatusCode);
        var active = await Read(await owner.PutAsJsonAsync($"{studio}/{slot}/publication",
            new { stateToken = draft.GetProperty("stateToken").GetGuid(), revisionId }));
        reviewed = true;
        await Read(await PriceAsync(owner, workspace, id));

        var title = $"/api/games/{id}";
        var clips = title + "/gamelets";
        var feed = await Read(await guest.GetAsync("/api/explore"));
        var card = Assert.Single(feed.GetProperty("items").EnumerateArray());
        Assert.Equal(slot, card.GetProperty("gameletId").GetGuid());
        Assert.Equal(mode, card.GetProperty("mode").GetString());
        Assert.Equal(JsonValueKind.Object, card.GetProperty("purchase").ValueKind);
        Assert.DoesNotContain("Private", feed.GetRawText());
        Assert.Equal(HttpStatusCode.PaymentRequired, (await guest.PostAsync(title + "/launch", null)).StatusCode);
        var launch = await Read(await guest.PostAsJsonAsync($"{clips}/{slot}/launch", new { revisionId }));
        var origin = launch.GetProperty("contentOrigin").GetString();
        var ticket = new Uri(launch.GetProperty("embedUrl").GetString()!).Fragment["#ticket=".Length..];
        using var session = await guest.PostAsJsonAsync(origin + "/__gamelet/session", new { ticket });
        Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);
        Assert.Equal(mode == "challenge", session.Headers.Contains("X-Ayrport-Gamelet"));
        var cookie = Assert.Single(session.Headers.GetValues("Set-Cookie")).Split(';')[0];
        async Task<HttpResponseMessage> FileRequest(string path, bool range = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, origin + "/" + path);
            request.Headers.Add("Cookie", cookie);
            if (range) request.Headers.Range = new(0, 1);
            return await guest.SendAsync(request);
        }
        using var entry = await FileRequest("index.html");
        Assert.Equal("<article>Free demo</article>", await entry.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await FileRequest("private.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FileRequest("previews/tide/index.html")).StatusCode);
        if (action is "listen" or "view")
        {
            var music = action == "listen";
            using var sample = await FileRequest(music ? "sample.mp3" : "cover.png");
            Assert.Equal(music ? "Free clip" : "Free cover", await sample.Content.ReadAsStringAsync());
            using var full = await FileRequest(music ? "recording.mp3" : "second.png", range: true);
            Assert.Equal(HttpStatusCode.NotFound, full.StatusCode);
        }

        // Reports capture the reviewed release and revision digest, never private package contents.
        await using var scope = people.Services.CreateAsyncScope();
        var reports = scope.ServiceProvider.GetRequiredService<IReportableContent>();
        var report = await reports.CopyAsync("title", id.ToString(), "buyer", default);
        Assert.Contains(release.Id.ToString(), report!.Text);
        Assert.Contains(revision.GetProperty("sha256").GetString()!, report.Text);
        Assert.DoesNotContain("Private", report.Text);
        bought.Add(TitleBinding.Resource(id));
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync(title + "/launch", null)).StatusCode);
        bought.Clear();
        Assert.Equal(HttpStatusCode.PaymentRequired, (await buyer.PostAsync(title + "/launch", null)).StatusCode);

        // Missing preview bytes block checkout even with a valid database inventory and an upstream offer.
        var file = Path.Combine(root, release.StorageKey, "previews/tide/index.html");
        File.Delete(file);
        var unavailable = await Read(await guest.GetAsync(title));
        Assert.Empty(unavailable.GetProperty("purchase").GetProperty("url").GetString()!);
        await File.WriteAllTextAsync(file, "<article>Free demo</article>");

        // A crash between the local transaction and the Accounts call must leave a durable withdrawal.
        if (mode == "challenge")
            await db.Games.Where(g => g.Id == id).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        else
        {
            var retired = await new GameletStudioStore(db).SaveAsync(new("owner", workspace, id, GameletChange.Retire,
                slot, StateToken: active.GetProperty("stateToken").GetGuid()), DateTimeOffset.UtcNow, default);
            Assert.Equal(GameletResult.Ok, retired.Result);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await FileRequest("index.html")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(clips)).StatusCode);
        var withdrawals = scope.ServiceProvider.GetRequiredService<CreatorMarket>();
        Assert.True(await withdrawals.Bindings.WaitingAsync(id, default));
        await withdrawals.FlushAsync(null, default);
        Assert.False(await withdrawals.Bindings.WaitingAsync(id, default));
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
}
