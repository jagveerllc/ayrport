using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Api;

public sealed partial class CreatorMarketPostgresTests
{
    private static string PoemPage(Guid release) => $"<article>Wave<br>Sail {release:N}</article>";

    private async Task<(Guid Title, Guid Release)> SeedPaidPoemAsync(AyrportDbContext db, string workspace)
    {
        var title = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Sail",
            change: TestVersions.Kind("read", "poem"));
        var release = db.WorkReleases.Local.Single().Id;
        await StoreAsync(db, release, "index.html", PoemPage(release));
        return (title, release);
    }

    /// <summary>The next version of the poem, checked and not active.</summary>
    private async Task<Guid> SeedReplacementAsync(AyrportDbContext db, Guid title, string name = "Sail",
        string audience = ContentRating.ForEveryone)
    {
        var release = TestVersions.Release(title, TestVersions.Kind("read", "poem")(TestVersions.Says(name, "2.0.0")) with
        {
            Content = new(audience, [])
        });
        release.InactiveSince = release.CreatedAt;
        db.WorkReleases.Add(release);
        await db.SaveChangesAsync();
        await StoreAsync(db, release.Id, "index.html", PoemPage(release.Id));
        return release.Id;
    }

    private static async Task AssertPoemAsync(HttpClient buyer, HttpClient player, Guid title, Guid release)
    {
        var frame = await WorkFrame.OpenAsync(player, await Read(await buyer.PostAsync($"/api/works/{title}/launch", null)));
        Assert.Equal(PoemPage(release), await frame.ReadAsync("index.html"));
    }

    [PostgresFact]
    public async Task A_title_for_sale_keeps_selling_its_version_until_its_owner_activates_the_exact_one_that_was_approved_next()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner", ("editor", WorkspaceRole.Member));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        using var owner = people.As("owner");
        using var buyer = people.As("buyer");
        using var editor = people.As("editor");
        using var guest = people.Anonymous();
        var (poem, original) = await SeedPaidPoemAsync(db, workspace);
        var studio = $"/api/workspaces/{workspace}/works/{poem}";
        var listing = $"/api/works/{poem}/listing";
        await Read(await PriceAsync(owner, workspace, poem));
        Approve();
        bought.Add(TitleBinding.Resource(poem));
        await AssertPoemAsync(buyer, guest, poem, original);
        async Task<string> Token() =>
            (await owner.GetFromJsonAsync<JsonElement>(studio)).GetProperty("stateToken").GetString()!;
        var next = await SeedReplacementAsync(db, poem);
        var activate = new { releaseId = next, stateToken = await Token() };
        var path = studio + "/active-release";
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(path, activate)).StatusCode);
        var submit = new { action = "offer", release = next };
        Assert.Equal(HttpStatusCode.NotFound, (await editor.PostAsJsonAsync(listing, submit)).StatusCode);
        foreach (var other in new[] { Guid.NewGuid(), original })
            Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(listing, submit with { release = other })).StatusCode);
        await Read(await owner.PostAsJsonAsync(listing, submit));
        Assert.Equal(next, calls[^1].Body.GetProperty("version").GetGuid());

        // The version that a visitor can buy.
        async Task<Guid> OfferedAsync()
        {
            var page = await Read(await guest.GetAsync($"/api/works/{poem}"));
            Assert.Contains("offer=listing-", page.GetProperty("purchase").GetProperty("url").GetString());
            return calls.Last(c => c.Path == "/v1/commerce/quote").Body.GetProperty("version").GetGuid();
        }
        Assert.Equal(("pending", original), (state, await OfferedAsync()));
        closed = true;
        foreach (var review in new[] { "pending", "rejected", "suspended" })
        {
            state = review;
            Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(path, activate)).StatusCode);
            await AssertPoemAsync(buyer, guest, poem, original);
            Assert.Null((await db.WorkReleases.AsNoTracking().SingleAsync(r => r.Id == original)).InactiveSince);
        }
        Assert.DoesNotContain(calls, c => c.Path == "/v1/commerce/listings/withdraw");
        Approve();
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PutAsJsonAsync(path, activate)).StatusCode);
        enabled = false;
        using var disabledOwner = people.As("owner");
        using var disabledBuyer = people.As("buyer");
        Assert.Equal(HttpStatusCode.Conflict, (await disabledOwner.PutAsJsonAsync(path, activate)).StatusCode);
        await AssertPoemAsync(disabledBuyer, guest, poem, original);
        enabled = true;
        await Read(await owner.PutAsJsonAsync(path, activate));
        Assert.Contains(calls, c => c.Path == "/v1/commerce/listings/withdraw" && c.Body.GetProperty("version").GetGuid() == original);
        Assert.Equal(("active", next.ToString()), (state, listingVersion));
        closed = false;
        Assert.Equal(next, await OfferedAsync());
        await AssertPoemAsync(buyer, guest, poem, next);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await guest.PostAsync($"/api/works/{poem}/launch", null)).StatusCode);
    }

    [PostgresFact]
    public async Task A_title_for_sale_whose_files_retention_removed_takes_only_a_version_that_its_owner_had_reviewed()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner", ("editor", WorkspaceRole.Member));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        using var owner = people.As("owner");
        using var editor = people.As("editor");
        using var buyer = people.As("buyer");
        using var guest = people.Anonymous();
        var (poem, original) = await SeedPaidPoemAsync(db, workspace);
        var studio = $"/api/workspaces/{workspace}/works/{poem}";
        var listing = $"/api/works/{poem}/listing";
        await Read(await PriceAsync(owner, workspace, poem));
        Approve();
        bought.Add(TitleBinding.Resource(poem));
        Assert.Equal(1, await new RetentionRepository(db).RemoveBuildsAsync([poem], DateTimeOffset.UtcNow, default));
        async Task<string> Token() =>
            (await owner.GetFromJsonAsync<JsonElement>(studio)).GetProperty("stateToken").GetString()!;
        var next = await SeedReplacementAsync(db, poem);
        var activate = new { releaseId = next, stateToken = await Token() };
        var path = studio + "/active-release";
        var submit = new { action = "offer", release = (Guid?)next };
        Assert.Equal(HttpStatusCode.NotFound, (await editor.PostAsJsonAsync(listing, submit)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(listing, submit with { release = null })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(listing, submit with { release = original })).StatusCode);
        await Read(await owner.GetAsync(listing));
        await Read(await owner.PostAsJsonAsync(listing, submit));
        Assert.Equal(next, calls[^1].Body.GetProperty("version").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(path, activate)).StatusCode);
        Assert.Null((await db.Works.AsNoTracking().SingleAsync()).ActiveReleaseId);
        Approve();
        await Read(await owner.PutAsJsonAsync(path, activate));
        var restored = await db.Works.AsNoTracking().SingleAsync();
        Assert.Equal(next, restored.ActiveReleaseId);
        Assert.False(restored.IsPublished);
        Assert.True(restored.CreatorSale);
        await Read(await owner.PutAsJsonAsync(studio + "/publication", PublicationBody.For(restored)));
        await AssertPoemAsync(buyer, guest, poem, next);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await guest.PostAsync($"/api/works/{poem}/launch", null)).StatusCode);
    }
    [PostgresFact]
    public async Task A_version_goes_to_review_with_its_own_name_and_rating_and_not_those_of_the_one_on_sale()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner");
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        using var owner = people.As("owner");
        var (poem, _) = await SeedPaidPoemAsync(db, workspace);
        (string?, string?) Sent() => (calls[^1].Body.GetProperty("label").GetString(), calls[^1].Body.GetProperty("rating").GetString());
        await Read(await PriceAsync(owner, workspace, poem));
        Assert.Equal(("Sail", "general"), Sent());
        Approve();
        var release = await SeedReplacementAsync(db, poem, "Night sail", ContentRating.ForAdults);
        await Read(await owner.PostAsJsonAsync($"/api/works/{poem}/listing", new { action = "offer", release }));
        Assert.Equal(("Night sail", "mature"), Sent());
        // A new price is for what is in review.
        await Read(await PriceAsync(owner, workspace, poem, price: 450));
        Assert.Equal(("price", ("Night sail", "mature")), (calls[^1].Body.GetProperty("action").GetString(), Sent()));
    }
}
