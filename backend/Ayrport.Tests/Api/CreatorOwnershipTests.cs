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
        var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, true, "Sail");
        var release = db.Works.Local.Single().ActiveReleaseId!.Value;
        await SeedEntryPointAsync(db, release);
        using var owner = people.As("owner");
        using var buyer = people.As("buyer");
        reviewed = true;
        await Read(await PriceAsync(owner, workspace, id));

        bought.Add(TitleBinding.Resource(id));
        var before = calls.Count;
        Assert.Equal(HttpStatusCode.OK, (await buyer.PostAsync($"/api/works/{id}/launch", null)).StatusCode);
        Assert.All(calls.Skip(before), c => Assert.Equal("/v1/commerce/access", c.Path));

        var page = await Read(await owner.GetAsync($"/api/works/{id}"));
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
        var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, true, "Sail");
        var release = db.Works.Local.Single().ActiveReleaseId!.Value;
        await SeedEntryPointAsync(db, release);
        using var owner = people.As("owner");
        using var guest = people.Anonymous();
        reviewed = true;
        await Read(await PriceAsync(owner, workspace, id, paid: false));
        Assert.Equal(JsonValueKind.Object, (await Read(await guest.GetAsync($"/api/works/{id}"))).GetProperty("tip").ValueKind);
        slow = true;
        var page = await Read(await guest.GetAsync($"/api/works/{id}"));
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (page.GetProperty("tip").ValueKind, page.GetProperty("purchase").ValueKind));
    }

    [PostgresFact]
    public async Task Another_owner_can_pause_a_sale_and_start_it_again_but_not_change_its_price()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner", ("partner", WorkspaceRole.Owner));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, true, "Sail");
        await SeedEntryPointAsync(db, db.Works.Local.Single().ActiveReleaseId!.Value);
        using var owner = people.As("owner");
        using var partner = people.As("partner");
        var listing = $"/api/works/{id}/listing";
        reviewed = true;
        await Read(await PriceAsync(owner, workspace, id));
        Assert.True((await Read(await partner.GetAsync(listing))).GetProperty("shared").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await PriceAsync(partner, workspace, id, price: 400)).StatusCode);
        Assert.Equal(300, await db.Works.AsNoTracking().Where(g => g.Id == id).Select(g => g.CreatorPrice).SingleAsync());
        foreach (var (action, expected) in new[] { ("pause", "paused"), ("offer", "active") })
            Assert.Equal(expected, (await Read(await partner.PostAsJsonAsync(listing, new { action }))).GetProperty("state").GetString());
    }
}
