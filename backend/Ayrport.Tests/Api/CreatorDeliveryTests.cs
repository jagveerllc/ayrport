using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

public sealed partial class CreatorMarketPostgresTests
{
    private IDeliveryMeter? meter;

    private sealed class VisitorMeter : IDeliveryMeter
    {
        internal bool Available { get; set; }

        public Task<DownloadRoom> CountAsync(string workspaceId, int? limitMb, string? subject, long bytes,
            CancellationToken ct = default) => Task.FromResult(DownloadRoom.Counted);

        public Task<bool> MayStartAsync(string workspaceId, int? limitMb, string? subject,
            CancellationToken ct = default) => Task.FromResult(subject != "buyer" || Available);
    }

    private async Task SeedEntryPointAsync(AyrportDbContext db, Guid release)
    {
        var file = await db.ReleaseFiles.SingleAsync(f => f.ReleaseId == release && f.Path == "index.html");
        var folder = Directory.CreateDirectory(Path.Combine(root, "releases", release.ToString("N")));
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, file.Path), new string('a', checked((int)file.Bytes)));
    }

    [PostgresFact]
    public async Task An_exhausted_visitor_or_missing_release_cannot_receive_a_checkout_opportunity()
    {
        var visitor = new VisitorMeter();
        meter = visitor;
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, true, "Sail");
        var release = db.Games.Local.Single().ActiveReleaseId!.Value;
        await SeedEntryPointAsync(db, release);
        using var owner = people.As("owner");
        using var buyer = people.As("buyer");
        state = "approved";
        var game = $"/api/games/{id}";
        await Read(await owner.PostAsJsonAsync(game + "/listing",
            new { policyRevision = 1, action = "publish", kind = "sale", version = release, revision = 1 }));

        async Task<string?> Link() =>
            (await Read(await buyer.GetAsync(game))).GetProperty("purchase").GetProperty("url").GetString();

        // A list asks for the price that everyone sees, in nobody's name. Only an offer to this person is a checkout opportunity.
        bool Quoted() => calls.Any(call => call.Path == "/v1/commerce/quote" && call.Body.GetProperty("accountSub").GetString() == "buyer");

        Assert.Equal("", await Link());
        await TeamPeople.AssertProblemAsync(await buyer.PostAsync(game + "/launch", null),
            HttpStatusCode.TooManyRequests, "visitor-download-limit");
        var catalog = await Read(await buyer.GetAsync("/api/games"));
        Assert.Equal("", Assert.Single(catalog.GetProperty("items").EnumerateArray())
            .GetProperty("purchase").GetProperty("url").GetString());
        Assert.False(Quoted());

        visitor.Available = true;
        File.Delete(Path.Combine(root, "releases", release.ToString("N"), "index.html"));
        Assert.Equal("", await Link());
        Assert.False(Quoted());
        await SeedEntryPointAsync(db, release);
        Assert.Contains("offer=listing-", await Link());

        // A returning buyer keeps their license. Normal delivery limits still apply.
        bought.Add(TitleBinding.Resource(id));
        visitor.Available = false;
        await TeamPeople.AssertProblemAsync(await buyer.PostAsync(game + "/launch", null),
            HttpStatusCode.TooManyRequests, "visitor-download-limit");
        visitor.Available = true;
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync(game + "/launch", null)).StatusCode);
    }

    [PostgresFact]
    public async Task Only_a_titles_own_page_asks_for_an_offer_and_lists_share_one_price()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, true, "Sail");
        var release = db.Games.Local.Single().ActiveReleaseId!.Value;
        await SeedEntryPointAsync(db, release);
        using var owner = people.As("owner");
        using var buyer = people.As("buyer");
        state = "approved";
        var game = $"/api/games/{id}";
        await Read(await owner.PostAsJsonAsync(game + "/listing",
            new { policyRevision = 1, action = "publish", kind = "sale", version = release, revision = 1 }));
        int Quotes() => calls.Count(call => call.Path == "/v1/commerce/quote");

        for (var visit = 0; visit < 2; visit++)
        {
            var card = Assert.Single((await Read(await buyer.GetAsync("/api/games"))).GetProperty("items").EnumerateArray());
            Assert.Equal("", card.GetProperty("purchase").GetProperty("url").GetString());
            Assert.Equal(300, card.GetProperty("purchase").GetProperty("offers")[0].GetProperty("amount").GetInt64());
        }
        Assert.Equal(JsonValueKind.Null, Assert.Single(calls, call => call.Path == "/v1/commerce/quote").Body.GetProperty("accountSub").ValueKind);

        Assert.Equal(HttpStatusCode.NotFound, (await buyer.GetAsync(game + "/scores")).StatusCode);
        Assert.Equal(1, Quotes());
        Assert.Contains("offer=listing-", (await Read(await buyer.GetAsync(game))).GetProperty("purchase").GetProperty("url").GetString());
        Assert.Equal(2, Quotes());

        bought.Add(TitleBinding.Resource(id));
        Assert.Equal(HttpStatusCode.OK, (await buyer.GetAsync(game + "/scores")).StatusCode);
        Assert.Equal(JsonValueKind.Null, Assert.Single((await Read(await buyer.GetAsync("/api/games"))).GetProperty("items").EnumerateArray())
            .GetProperty("purchase").ValueKind);
        Assert.Equal(2, Quotes());
    }
}
