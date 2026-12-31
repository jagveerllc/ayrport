using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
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
    private static readonly string PoemManifest = new ArtifactProfile("read", ["poem"], [], [], []).ToJson();

    private static string PoemPage(Guid release) => $"<article>Wave<br>Sail {release:N}</article>";

    private async Task StorePoemAsync(AyrportDbContext db, ReleaseFileRecord entry)
    {
        var page = Encoding.UTF8.GetBytes(PoemPage(entry.ReleaseId));
        entry.Bytes = page.Length;
        entry.Sha256 = Convert.ToHexStringLower(SHA256.HashData(page));
        var folder = Directory.CreateDirectory(Path.Combine(root, "releases", entry.ReleaseId.ToString("N")));
        await File.WriteAllBytesAsync(Path.Combine(folder.FullName, entry.Path), page);
        var manifest = Encoding.UTF8.GetBytes(PoemManifest);
        await File.WriteAllBytesAsync(Path.Combine(folder.FullName, WorkPackageManifest.FileName), manifest);
        db.ReleaseFiles.Add(new ReleaseFileRecord
        {
            ReleaseId = entry.ReleaseId, Path = WorkPackageManifest.FileName, Bytes = manifest.Length,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(manifest))
        });
        await db.SaveChangesAsync();
    }

    private async Task<(Guid Title, Guid Release)> SeedPaidPoemAsync(AyrportDbContext db, string workspace)
    {
        var title = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Sail");
        var original = db.WorkReleases.Local.Single();
        original.ArtifactJson = PoemManifest;
        await StorePoemAsync(db, db.ReleaseFiles.Local.Single());
        return (title, original.Id);
    }

    private async Task<Guid> SeedReplacementAsync(AyrportDbContext db, Guid title)
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        db.WorkReleases.Add(new WorkReleaseRecord
        {
            Id = id, WorkId = title, StorageKey = $"releases/{id:N}", ArtifactJson = PoemManifest,
            IsValidated = true, CreatedAt = now, ValidatedAt = now, InactiveSince = now, Sha256 = new string('c', 64)
        });
        var entry = new ReleaseFileRecord { ReleaseId = id, Path = "index.html", Sha256 = "" };
        db.ReleaseFiles.Add(entry);
        await StorePoemAsync(db, entry);
        return id;
    }

    private static async Task AssertPoemAsync(HttpClient buyer, HttpClient player, Guid title, Guid release)
    {
        var launch = await Read(await buyer.PostAsync($"/api/works/{title}/launch", null));
        var origin = launch.GetProperty("contentOrigin").GetString();
        var ticket = new Uri(launch.GetProperty("embedUrl").GetString()!).Fragment["#ticket=".Length..];
        using var session = await player.PostAsJsonAsync(origin + "/__session", new { ticket });
        Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Get, origin + "/index.html");
        request.Headers.Add("Cookie", Assert.Single(session.Headers.GetValues("Set-Cookie")).Split(';')[0]);
        using var entry = await player.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, entry.StatusCode);
        Assert.Equal(PoemPage(release), await entry.Content.ReadAsStringAsync());
    }

    [PostgresFact]
    public async Task Paid_artifacts_keep_the_prior_release_until_the_owner_activates_the_exact_approved_replacement()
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
        await AssertPoemAsync(buyer, guest, poem, next);
        Assert.Equal(HttpStatusCode.PaymentRequired, (await guest.PostAsync($"/api/works/{poem}/launch", null)).StatusCode);
    }

    [PostgresFact]
    public async Task Paid_artifacts_removed_by_retention_accept_only_an_owner_reviewed_replacement()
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
}
