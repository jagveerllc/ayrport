using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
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
    [PostgresFact]
    public async Task While_Accounts_is_silent_nobody_opens_a_title_for_sale_and_lists_show_it_closed()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        using var owner = people.As("owner");
        using var guest = people.Anonymous();
        using var reader = people.As("reader");
        using var buyer = people.As("buyer");
        var (id, release) = await SeedPaidPoemAsync(db, workspace);
        reviewed = true;
        await Read(await PriceAsync(owner, workspace, id));
        bought.Add(TitleBinding.Resource(id));
        var launch = $"/api/works/{id}/launch";
        var frame = await WorkFrame.OpenAsync(guest, await Read(await buyer.PostAsync(launch, null)));

        offline = true;
        // Nobody knows who bought it, so who did waits too. A visitor can't be told what it costs.
        foreach (var person in new[] { guest, reader, buyer })
            await TeamPeople.AssertProblemAsync(await person.PostAsync(launch, null),
                HttpStatusCode.ServiceUnavailable, "accounts-unavailable");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await frame.GetAsync("index.html")).StatusCode);
        foreach (var person in new[] { guest, reader, buyer })
        {
            var card = Assert.Single((await Read(await person.GetAsync("/api/works"))).GetProperty("items").EnumerateArray());
            Assert.Equal("""{"url":"","offers":[]}""", card.GetProperty("purchase").GetRawText());
        }

        offline = false;
        Assert.Equal(PoemPage(release), await frame.ReadAsync("index.html"));
    }

    [PostgresFact]
    public async Task A_title_for_sale_is_never_downloaded_and_its_page_doesnt_say_where_its_files_are()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        using var owner = people.As("owner");
        using var guest = people.Anonymous();
        using var buyer = people.As("buyer");
        string[] files = ["index.html", "story/one.html", "story/two.html", "free/opening.html", ReleasePackages.Work];
        var id = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Sail", change: says => says with
        {
            Action = "read", Categories = ["story"], Chapters = [new("first", "One", files[1]), new("second", "Two", files[2])],
            Previews = [new("opening", WorkPreview.Excerpt, "Opening", 15, files[3], ContinueAt: "second", Files: [files[3]])]
        });
        var release = db.WorkReleases.Local.Single();
        foreach (var file in files[..^1]) await StoreAsync(db, release.Id, file, file);
        var kept = Path.Combine(root, release.StorageKey, ReleasePackages.Work);
        Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
        await File.WriteAllBytesAsync(kept, new byte[release.PackageBytes]);
        var row = db.Works.Where(w => w.Id == id);
        await row.ExecuteUpdateAsync(set => set.SetProperty(w => w.Download, true));

        var work = $"/api/works/{id}";
        Assert.True((await Read(await guest.GetAsync(work))).GetProperty("download").GetBoolean());
        var address = (await Read(await guest.PostAsync(work + "/downloads", null))).GetProperty("address").GetString();
        Assert.Equal(release.PackageBytes, (await guest.GetByteArrayAsync(address)).Length);
        Assert.Contains("can’t be downloaded", await Refused(await PriceAsync(owner, workspace, id), HttpStatusCode.Conflict));
        await Read(await owner.PutAsJsonAsync($"/api/workspaces/{workspace}/works/{id}",
            new { stateToken = StateTokens.Of(await row.AsNoTracking().SingleAsync()), paid = true, price = 300, download = false }));

        // It is the sale that refuses, not only the switch. An address from before is worth nothing either.
        await row.ExecuteUpdateAsync(set => set.SetProperty(w => w.Download, true));
        bought.Add(TitleBinding.Resource(id));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(address)).StatusCode);
        foreach (var person in new[] { guest, buyer })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await person.PostAsync(work + "/downloads", null)).StatusCode);
            var page = await Read(await person.GetAsync(work));
            Assert.False(page.GetProperty("download").GetBoolean());
            Assert.Equal("""[{"id":"first","title":"One"},{"id":"second","title":"Two"}]""",
                page.GetProperty("file").GetProperty("chapters").GetRawText());
            Assert.All(files, file => Assert.DoesNotContain(file, page.GetRawText()));
        }
    }
}
