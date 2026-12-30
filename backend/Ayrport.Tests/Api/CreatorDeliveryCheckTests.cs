using System.Net;
using System.Net.Http.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Api;

public sealed partial class CreatorMarketPostgresTests
{
    [PostgresFact]
    public async Task Incomplete_artifact_stays_locked_without_checkout_even_when_Accounts_would_offer_it()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public);
        var release = db.GameReleases.Local.Single();
        release.ArtifactJson = new ArtifactProfile("listen", ["music"], [], [], []).ToJson();
        await db.SaveChangesAsync();
        await SeedEntryPointAsync(db, release.Id);
        using var owner = people.As("owner");
        using var guest = people.Anonymous();
        using var service = people.Anonymous();
        using var buyer = people.As("buyer");
        Assert.Equal(HttpStatusCode.BadRequest, (await PriceAsync(owner, workspace, id)).StatusCode);

        // Simulate existing grants surviving a stricter sample policy. The upstream quote service
        // would still return an offer. No page, listing, or delivery check should use it.
        var title = db.Games.Local.Single();
        title.CreatorSale = true;
        title.CreatorProduct = "ayrport";
        title.CreatorPrice = 300;
        await db.SaveChangesAsync();
        var resource = TitleBinding.Resource(id);
        bought.Add(resource);
        var path = $"/api/games/{id}";
        var detail = await Read(await guest.GetAsync(path));
        Assert.Empty(detail.GetProperty("purchase").GetProperty("url").GetString()!);
        var card = Assert.Single((await Read(await guest.GetAsync("/api/games"))).GetProperty("items").EnumerateArray());
        Assert.Empty(card.GetProperty("purchase").GetProperty("offers").EnumerateArray());
        Assert.Equal(HttpStatusCode.PaymentRequired, (await guest.PostAsync(path + "/launch", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync(path + "/launch", null)).StatusCode);
        service.DefaultRequestHeaders.Add("X-Delivery-Key", new string('k', 32));
        var request = new { id = Guid.NewGuid().ToString("N"), product = "ayrport", resource,
            version = release.Id, kind = "sale", subject = "visitor" };
        Assert.Equal(HttpStatusCode.NotFound,
            (await service.PostAsJsonAsync("/api/commerce/delivery-check", request)).StatusCode);
        Assert.DoesNotContain(calls, call => call.Path is "/v1/commerce/quote" or "/v1/commerce/listings");
    }

    [PostgresFact]
    public async Task Checkout_rechecks_the_exact_bound_edition_and_subject_without_minting_another_quote()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        using var owner = people.As("owner");
        using var service = people.Anonymous();
        var id = await PlayableGames.PoemAsync(db, workspace, GameAudience.Public, "Sail",
            new EditionInput { Text="Wave\nA verse", Excerpt="Wave" });
        var version = db.Games.Local.Single().ActiveReleaseId!.Value;
        reviewed = true;
        await Read(await PriceAsync(owner, workspace, id));
        var request = new { id=Guid.NewGuid().ToString("N"), product="ayrport", resource=TitleBinding.Resource(id),
            version, kind="sale", subject="buyer" };
        const string path = "/api/commerce/delivery-check";
        Assert.Equal(HttpStatusCode.NotFound,(await service.PostAsJsonAsync(path,request)).StatusCode);
        foreach (var body in new HttpContent?[] { null, new StringContent("{"), JsonContent.Create("x"), new StringContent("{", null, "application/json") })
            Assert.Equal(HttpStatusCode.NotFound,(await service.PostAsync(path,body)).StatusCode);
        service.DefaultRequestHeaders.Add("X-Delivery-Key",new string('k',32));
        Assert.Equal(HttpStatusCode.NotFound,(await service.PostAsJsonAsync(path,request with {version=Guid.NewGuid()})).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await service.PostAsJsonAsync(path,request with {kind="tip"})).StatusCode);
        using var response = await service.PostAsJsonAsync(path,request);
        Assert.Equal(HttpStatusCode.NoContent,response.StatusCode);
        Assert.Equal(request.id,response.Headers.GetValues("X-Delivery-Check").Single());
        Assert.DoesNotContain(calls,c => c.Path=="/v1/commerce/quote");
    }
}
