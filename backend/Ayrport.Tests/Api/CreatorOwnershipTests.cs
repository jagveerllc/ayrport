using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

public sealed partial class CreatorMarketPostgresTests
{
    [PostgresFact]
    public async Task A_launch_asks_only_whether_it_was_bought_and_a_seller_sees_the_price_of_their_title()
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
        await Read(await owner.PostAsJsonAsync($"/api/games/{id}/listing",
            new { policyRevision = 1, action = "publish", kind = "sale", version = release, revision = 1 }));

        bought.Add(TitleBinding.Resource(id));
        var before = calls.Count;
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync($"/api/games/{id}/launch", null)).StatusCode);
        Assert.All(calls.Skip(before), c => Assert.Equal("/v1/commerce/access", c.Path));

        var page = await Read(await owner.GetAsync($"/api/games/{id}"));
        var purchase = page.GetProperty("purchase");
        Assert.EndsWith($"resource=title-{id:N}&view=sell", purchase.GetProperty("url").GetString());
        Assert.Equal(300, Assert.Single(purchase.GetProperty("offers").EnumerateArray()).GetProperty("amount").GetInt32());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("tip").ValueKind);
    }

    [PostgresFact]
    public async Task A_free_title_opens_without_its_tip_while_Accounts_is_slow()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, true, "Sail");
        var release = db.Games.Local.Single().ActiveReleaseId!.Value;
        await SeedEntryPointAsync(db, release);
        using var owner = people.As("owner");
        using var guest = people.Anonymous();
        state = "approved";
        await Read(await owner.PostAsJsonAsync($"/api/games/{id}/listing",
            new { policyRevision = 1, action = "publish", kind = "tip", version = release, revision = 1 }));
        Assert.Equal(JsonValueKind.Object, (await Read(await guest.GetAsync($"/api/games/{id}"))).GetProperty("tip").ValueKind);
        slow = true;
        var page = await Read(await guest.GetAsync($"/api/games/{id}"));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (page.GetProperty("tip").ValueKind, page.GetProperty("purchase").ValueKind));
    }

    [PostgresFact]
    public async Task Another_owner_can_pause_a_title_and_submit_an_update_but_not_publish_its_offer()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner", ("partner", WorkspaceRole.Owner));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, true, "Sail");
        var release = db.Games.Local.Single().ActiveReleaseId!.Value;
        await SeedEntryPointAsync(db, release);
        using var partner = people.As("partner");
        var listing = $"/api/games/{id}/listing";
        state = "approved";
        Assert.True((await Read(await partner.PostAsJsonAsync(listing + "/status", new { kind = "sale" }))).GetProperty("shared").GetBoolean());
        var body = new { policyRevision = 1, action = "publish", kind = "sale", version = release, revision = 1 };
        Assert.Equal(HttpStatusCode.Forbidden, (await partner.PostAsJsonAsync(listing, body)).StatusCode);
        Assert.False(await db.Games.AsNoTracking().Where(g => g.Id == id).Select(g => g.CreatorSale).SingleAsync());
        state = "active";
        Assert.Equal("paused", (await Read(await partner.PostAsJsonAsync(listing, body with { action = "pause" }))).GetProperty("state").GetString());
    }
}
