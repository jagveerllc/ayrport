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
    [PostgresFact]
    public async Task Paid_editions_keep_the_prior_release_until_the_owner_activates_the_exact_approved_replacement()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner", ("editor", WorkspaceRole.Member));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        using var owner = people.As("owner");
        using var buyer = people.As("buyer");
        using var editor = people.As("editor");
        using var guest = people.Anonymous();
        var poem = await PlayableGames.PoemAsync(db, workspace, GameAudience.Public, "Sail",
            new EditionInput { Author = "A", Language = "en", Text = "Wave\nFirst paid text", Excerpt = "Wave" });
        var original = db.Games.Local.Single().ActiveReleaseId!.Value;
        var studio = $"/api/workspaces/{workspace}/games/{poem}";
        var reader = $"/api/works/{poem}";
        var listing = $"/api/games/{poem}/listing";
        await Read(await PriceAsync(owner, workspace, poem));
        Approve();
        bought.Add(TitleBinding.Resource(poem));
        Assert.Contains("First paid text", await buyer.GetStringAsync(reader));
        async Task<string> Token() =>
            (await owner.GetFromJsonAsync<JsonElement>(studio)).GetProperty("stateToken").GetString()!;
        var revised = new { author = "A", language = "en", text = "Wave\nSecond paid text", excerpt = "Wave", stateToken = await Token() };
        var edition = await Read(await owner.PostAsJsonAsync(studio + "/editions", revised));
        var next = edition.GetProperty("releaseId").GetGuid();
        Assert.NotEqual(original, next);
        var activate = new { releaseId = next, stateToken = await Token() };
        var path = studio + "/active-release";
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(path, activate)).StatusCode);
        var submit = new { action = "offer", release = next };
        Assert.Equal(HttpStatusCode.NotFound, (await editor.PostAsJsonAsync(listing, submit)).StatusCode);
        foreach (var other in new[] { Guid.NewGuid(), original })
            Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(listing, submit with { release = other })).StatusCode);
        await Read(await owner.PostAsJsonAsync(listing, submit));
        Assert.Equal(next, calls[^1].Body.GetProperty("version").GetGuid());
        closed = true;
        foreach (var review in new[] { "pending", "rejected", "suspended" })
        {
            state = review;
            Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(path, activate)).StatusCode);
            Assert.Contains("First paid text", await buyer.GetStringAsync(reader));
            Assert.Null((await db.GameReleases.AsNoTracking().SingleAsync(r => r.Id == original)).InactiveSince);
        }
        Assert.DoesNotContain(calls, c => c.Path == "/v1/commerce/listings/withdraw");
        Approve();
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PutAsJsonAsync(path, activate)).StatusCode);
        enabled = false;
        using var disabledOwner = people.As("owner");
        using var disabledBuyer = people.As("buyer");
        Assert.Equal(HttpStatusCode.Conflict, (await disabledOwner.PutAsJsonAsync(path, activate)).StatusCode);
        Assert.Contains("First paid text", await disabledBuyer.GetStringAsync(reader));
        enabled = true;
        await Read(await owner.PutAsJsonAsync(path, activate));
        Assert.Contains(calls, c => c.Path == "/v1/commerce/listings/withdraw" && c.Body.GetProperty("version").GetGuid() == original);
        Assert.Equal(("active", next.ToString()), (state, listingVersion));
        var delivered = await Read(await buyer.GetAsync(reader));
        Assert.Equal(next, delivered.GetProperty("releaseId").GetGuid());
        Assert.Contains("Second paid text", delivered.GetProperty("edition").GetProperty("text").GetString());
        Assert.DoesNotContain("Second paid text", await guest.GetStringAsync(reader));
    }

    [PostgresFact]
    public async Task Paid_editions_removed_by_retention_accept_only_an_owner_reviewed_replacement()
    {
        await using var people = await StartAsync();
        var workspace = people.Accounts.Team("works", "owner", ("editor", WorkspaceRole.Member));
        people.Accounts.Publish(workspace);
        await using var db = people.Db();
        using var owner = people.As("owner");
        using var editor = people.As("editor");
        using var buyer = people.As("buyer");
        var poem = await PlayableGames.PoemAsync(db, workspace, GameAudience.Public, "Sail",
            new EditionInput { Author = "A", Language = "en", Text = "Wave\nFirst paid text", Excerpt = "Wave" });
        var original = db.Games.Local.Single().ActiveReleaseId!.Value;
        var studio = $"/api/workspaces/{workspace}/games/{poem}";
        var listing = $"/api/games/{poem}/listing";
        await Read(await PriceAsync(owner, workspace, poem));
        Approve();
        bought.Add(TitleBinding.Resource(poem));
        Assert.Equal(1, await new RetentionRepository(db).RemoveBuildsAsync([poem], DateTimeOffset.UtcNow, default));
        async Task<string> Token() =>
            (await owner.GetFromJsonAsync<JsonElement>(studio)).GetProperty("stateToken").GetString()!;
        var revised = new { author = "A", language = "en", text = "Wave\nRestored paid text", excerpt = "Wave", stateToken = await Token() };
        var edition = await Read(await owner.PostAsJsonAsync(studio + "/editions", revised));
        var next = edition.GetProperty("releaseId").GetGuid();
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
        Assert.Null((await db.Games.AsNoTracking().SingleAsync()).ActiveReleaseId);
        Approve();
        await Read(await owner.PutAsJsonAsync(path, activate));
        var restored = await db.Games.AsNoTracking().SingleAsync();
        Assert.Equal(next, restored.ActiveReleaseId);
        Assert.False(restored.IsPublished);
        Assert.True(restored.CreatorSale);
        await Read(await owner.PutAsJsonAsync(studio + "/publication", PublicationBody.For(restored)));
        Assert.Contains("Restored paid text", await buyer.GetStringAsync($"/api/works/{poem}"));
        using var guest = people.Anonymous();
        Assert.DoesNotContain("Restored paid text", await guest.GetStringAsync($"/api/works/{poem}"));
    }
}
