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
    public async Task Checkout_rechecks_the_exact_bound_edition_and_subject_without_minting_another_quote()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        using var owner = people.As("owner");
        using var service = people.Anonymous();
        var id = await PlayableGames.PoemAsync(db, workspace, GameAudience.Public, "Sail",
            new EditionInput { Author="A", Language="en", Text="Wave\nA verse", Excerpt="Wave" });
        var version = db.Games.Local.Single().ActiveReleaseId!.Value;
        state = "approved";
        await Read(await owner.PostAsJsonAsync($"/api/games/{id}/listing",
            new { policyRevision = 1, kind = "sale", action = "publish", version, revision = 1 }));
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
