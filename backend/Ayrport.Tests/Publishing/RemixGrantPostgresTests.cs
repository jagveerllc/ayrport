using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ayrport.Api.Delivery;
using Ayrport.Api.Remixes;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Format;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Ayrport.Tests.Media.WorkMediaApi;

namespace Ayrport.Tests.Publishing;

public sealed class RemixGrantPostgresTests
{
    private const string Text = "Rain on the sill\nbecomes a river.";
    private const string Credit = "A. Author";
    private sealed record Status(Guid? ActiveGrantId, RemixOffer? Offer, string[]? Files);

    internal static AyrportApiFactory Server(WorkMediaApi api) => new(new()
    {
        ["ConnectionStrings:Database"] = api.Services.GetRequiredService<IConfiguration>().GetConnectionString("Database"),
        ["Remixes:Enabled"] = "true", ["Projects:Enabled"] = "true",
        ["Storage:Mode"] = "local", ["Storage:Root"] = api.Root, ["Processing:Mode"] = "local",
        ["WorkDelivery:Enabled"] = "true"
    }) { Accounts = api.Accounts };

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string PathFor(WorkMediaApi api, Guid id, string? workspace = null) =>
        $"/api/workspaces/{workspace ?? api.WorkspaceId}/works/{id}/remix";

    /// <summary>A published poem with everything that its contents list can say about its origin and its rights.</summary>
    internal static readonly WorkContents River = TestVersions.Says("River") with
    {
        Action = "read", Categories = ["poem"], Copyright = "© Mara Example", License = new("CC-BY-4.0"), Date = "2026-01-02",
        Changes = "A second verse.", Homepage = "https://river.example/", BasedOn = [new("Rain", [new("Jo Example")])]
    };

    /// <summary>A public title with a version of text files and a cover, and a newer draft.</summary>
    internal static Task<Guid> SeedAsync(WorkMediaApi api, string? workspace = null) => api.DbAsync(async db =>
    {
        var title = TestVersions.Work(workspace ?? api.WorkspaceId, River.Title);
        (title.Audience, title.IsPublished, title.FirstPublishedAt) = (WorkAudience.Public, true, DateTimeOffset.UtcNow);
        await db.KnowAsync(title.WorkspaceId);
        var release = await VersionAsync(api, db, title.Id, River with { Id = Guid.NewGuid() });
        title.Describe(release);
        title.ActiveReleaseId = release.Id;
        db.Works.Add(title);
        const string secret = """{"secret":"unsent draft"}""";
        db.WorkDrafts.Add(new WorkDraftRecord
        {
            WorkId = title.Id, Revision = Guid.NewGuid(), Content = secret, Bytes = secret.Length, UpdatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        return title.Id;
    });

    /// <summary>Its version, with what storage has of it.</summary>
    private static async Task<WorkReleaseRecord> VersionAsync(WorkMediaApi api, AyrportDbContext db, Guid work, WorkContents says)
    {
        var id = Guid.NewGuid();
        using var package = new MemoryStream();
        var list = JsonNode.Parse(TestVersions.Json(says))!;
        list["files"] = new JsonArray(new JsonObject { ["path"] = "notes.txt", ["description"] = "What was left out" });
        (string Path, byte[] Data)[] files = [("cover.png", PlainCover.Draw(null)), ("index.html", Encoding.UTF8.GetBytes(Text)), ("notes.txt", "Two verses"u8.ToArray())];
        var packed = await AyrPack.WriteAsync([AyrPart.Of("ayr.json", Encoding.UTF8.GetBytes(list.ToJsonString())),
            .. files.Select(file => AyrPart.Of(file.Path, file.Data))], package);
        foreach (var (path, data) in files.Append((ReleasePackages.Work, package.ToArray())))
        {
            var file = WorkDeliveryConfig.LocalPath(api.Services, id, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, data);
        }
        var release = TestVersions.Release(work, says, id);
        (release.Fingerprint, release.PackageBytes, release.CoverSha256) = (packed.Fingerprint, package.Length, packed.Find("cover.png")!.Sha256!);
        db.WorkReleases.Add(release);
        db.ReleaseFiles.AddRange(files.Select(file => packed.Find(file.Path)!)
            .Select(file => TestVersions.File(id, file.Name, file.Type!, file.Size, file.Sha256)));
        return release;
    }

    private static object Approval(RemixOffer offer, bool rightsConfirmed = true, string credit = Credit) =>
        new { offer.ReleaseId, offer.Digest, offer.TermsVersion, offer.Terms, credit, rightsConfirmed };

    internal static async Task<RemixOffer> GrantAsync(HttpClient owner, WorkMediaApi api, Guid id, string? workspace = null)
    {
        var path = PathFor(api, id, workspace);
        var preview = await owner.GetFromJsonAsync<Status>(path);
        Assert.Null(preview!.ActiveGrantId);
        var offer = Assert.IsType<RemixOffer>(preview.Offer);
        Assert.Equal(["ayr.json", "index.html", "notes.txt"], preview.Files!);
        using var result = await owner.PostAsJsonAsync(path, Approval(offer));
        Assert.True(result.IsSuccessStatusCode, await result.Content.ReadAsStringAsync());
        var saved = (await result.Content.ReadFromJsonAsync<Status>())!;
        Assert.NotNull(saved.ActiveGrantId);
        Assert.Equal(saved.ActiveGrantId, saved.Offer!.GrantId);
        Assert.Equal(offer.Digest, saved.Offer.Digest);
        Assert.Equal(Credit, saved.Offer.Credit);
        return saved.Offer;
    }

    [PostgresFact]
    public async Task Only_owner_can_approve_exact_components_terms_and_credit_or_withdraw_the_named_offer()
    {
        await using var api = await StartAsync();
        var id = await SeedAsync(api);
        var path = PathFor(api, id);
        await using var server = Server(api);
        await using var host = server.WithWebHostBuilder(b => b.UseTestSubject(Owner));
        using var owner = host.CreateClient();
        using var guest = server.CreateClient();
        using var key = server.ClientFor(await TestKeys.MakeAsync(owner, api.WorkspaceId, AgentScopes.Read, AgentScopes.Write));
        Assert.False((await key.GetAsync(path)).IsSuccessStatusCode);
        Assert.Empty((await guest.GetFromJsonAsync<RemixOffer[]>("/api/remixes"))!);
        var preview = (await owner.GetFromJsonAsync<Status>(path))!;
        var offer = preview.Offer!;
        Assert.Equal("All 3 text files of this version", Assert.Single(offer.Components));
        Assert.False((await key.PostAsJsonAsync(path, Approval(offer))).IsSuccessStatusCode);
        api.Accounts.Join(api.WorkspaceId, Owner, WorkspaceRole.Admin);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync(path, Approval(offer))).StatusCode);
        api.Accounts.Join(api.WorkspaceId, Owner, WorkspaceRole.Owner);
        foreach (var bad in new[] { Approval(offer, false), Approval(offer, credit: " "), Approval(offer, credit: "a\nb") })
            Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(path, bad)).StatusCode);
        foreach (var stale in new[]
        {
            offer with { Terms = "" }, offer with { TermsVersion = "draft" },
            offer with { Digest = new string('a', 64) }, offer with { ReleaseId = Guid.NewGuid() }
        })
            Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(path, Approval(stale))).StatusCode);
        var grant = await GrantAsync(owner, api, id);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(path, Approval(offer, credit: "Other"))).StatusCode);
        var saved = await api.DbAsync(db => db.RemixGrants.SingleAsync());
        Assert.Equal((Owner, offer.ReleaseId, Credit, offer.Terms, offer.Digest),
            (saved.Grantor, saved.ReleaseId, saved.Credit, saved.Terms, saved.Digest));
        using var listing = await guest.GetAsync("/api/remixes");
        Assert.True(listing.Headers.CacheControl?.NoStore);
        var json = await listing.Content.ReadAsStringAsync();
        foreach (var secret in new[] { Owner, api.WorkspaceId, "Rain", "unsent draft" }) Assert.DoesNotContain(secret, json);
        Assert.Equal(grant.GrantId, Assert.Single(JsonSerializer.Deserialize<RemixOffer[]>(json, Json)!).GrantId);

        var withdraw = path + "?grantId=" + grant.GrantId;
        // The original host does not have the remix switch enabled.
        Assert.Null((await (await api.GetAsync(path, Owner)).Content.ReadFromJsonAsync<Status>())!.Offer);
        Assert.Equal(HttpStatusCode.NoContent, (await api.SendAsync(HttpMethod.Delete, withdraw, Owner)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync("/api/remixes/" + grant.GrantId)).StatusCode);
        saved = await api.DbAsync(db => db.RemixGrants.SingleAsync());
        Assert.NotNull(saved.WithdrawnAt);
        Assert.Equal(("", ""), (saved.Grantor, saved.Credit));
        var renewed = await GrantAsync(owner, api, id);
        Assert.NotEqual(grant.GrantId, renewed.GrantId);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(withdraw)).StatusCode);
        Assert.Equal(renewed.GrantId, Assert.Single((await guest.GetFromJsonAsync<RemixOffer[]>("/api/remixes"))!).GrantId);
    }

    [PostgresFact]
    public async Task Discovery_can_continue_past_a_full_page_of_lapsed_offers()
    {
        await using var api = await StartAsync();
        await using var server = Server(api);
        await using var host = server.WithWebHostBuilder(b => b.UseTestSubject(Owner));
        using var owner = host.CreateClient();
        using var guest = server.CreateClient();
        var active = api.Accounts.Team("active", Owner);
        api.Accounts.Publish(active);
        var older = await GrantAsync(owner, api, await SeedAsync(api, workspace: active), active);
        for (var i = 0; i < 24; i++) await GrantAsync(owner, api, await SeedAsync(api));

        const string path = "/api/remixes";
        const string header = "X-Ayrport-Next-Cursor";
        Assert.Equal(24, (await guest.GetFromJsonAsync<RemixOffer[]>(path))!.Length);
        api.Accounts.Publish(api.WorkspaceId, DateTimeOffset.UtcNow.AddDays(-1));
        using var first = await guest.GetAsync(path);
        Assert.Empty((await first.Content.ReadFromJsonAsync<RemixOffer[]>())!);
        var cursor = Assert.Single(first.Headers.GetValues(header));
        Assert.DoesNotContain(api.WorkspaceId, cursor);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(path + "/" + older.GrantId)).StatusCode);

        // A new grant must not move the page boundary.
        await GrantAsync(owner, api, await SeedAsync(api, workspace: active), active);
        using var last = await guest.GetAsync(path + "?cursor=" + cursor);
        Assert.False(last.Headers.Contains(header));
        Assert.Equal(older.GrantId, Assert.Single((await last.Content.ReadFromJsonAsync<RemixOffer[]>())!).GrantId);
        Assert.Equal(HttpStatusCode.BadRequest, (await guest.GetAsync(path + "?cursor=bad")).StatusCode);
    }

    [PostgresFact]
    public async Task Public_offer_tracks_availability_and_never_follows_a_replacement_release()
    {
        await using var api = await StartAsync();
        await using var server = Server(api);
        await using var host = server.WithWebHostBuilder(b => b.UseTestSubject(Owner));
        using var owner = host.CreateClient();
        using var guest = server.CreateClient();
        var id = await SeedAsync(api);
        var grant = await GrantAsync(owner, api, id);
        var review = "/api/remixes/" + grant.GrantId;

        async Task Refused()
        {
            Assert.Empty((await guest.GetFromJsonAsync<RemixOffer[]>("/api/remixes"))!);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(review)).StatusCode);
        }
        async Task Change(Action<WorkRecord> change) => await api.DbAsync(async db =>
        {
            change(await db.Works.SingleAsync(g => g.Id == id));
            await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(review)).StatusCode);
        await Change(g => g.CreatorSale = true);
        await Refused();
        await Change(g => { g.CreatorSale = false; g.CreatorTips = true; });
        await Refused();
        await Change(g => { g.CreatorTips = false; g.HiddenAt = DateTimeOffset.UtcNow; });
        await Refused();
        await Change(g => { g.HiddenAt = null; g.ContentAudience = ContentRating.ForAdults; });
        await Refused();
        await Change(g => g.ContentAudience = ContentRating.NotSaid);
        await Refused();
        await Change(g => { g.ContentAudience = ContentRating.ForEveryone; g.Audience = WorkAudience.Unlisted; });
        await Refused();
        await Change(g => { g.Audience = WorkAudience.Public; g.IsPublished = false; });
        await Refused();
        await Change(g => g.IsPublished = true);
        await api.DbAsync(db => db.HideAsync(api.WorkspaceId));
        await Refused();
        await api.DbAsync(db => db.HideAsync(api.WorkspaceId, false));
        api.Accounts.Join(api.WorkspaceId, Owner, WorkspaceRole.Member);
        await Refused();
        api.Accounts.Join(api.WorkspaceId, Owner, WorkspaceRole.Owner);
        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["monthly_delivery_mb"] = 0 });
        await Refused();
        api.Accounts.Publish(api.WorkspaceId, DateTimeOffset.UtcNow.AddDays(-1));
        await Refused();
        api.Accounts.Publish(api.WorkspaceId);
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(review)).StatusCode);

        await using var priced = server.WithWebHostBuilder(b =>
            b.UseSetting($"Commerce:Resources:{id}", "priced-poem").UseTestSubject(Viewer));
        api.Accounts.Purchases[("priced-poem", Viewer)] = DateTimeOffset.UtcNow;
        using var buyer = priced.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await buyer.GetAsync(review)).StatusCode);

        var next = await api.DbAsync(async db =>
        {
            var release = await VersionAsync(api, db, id, River with { Version = "1.1.0" });
            await db.SaveChangesAsync();
            return release.Id;
        });
        await Change(g => g.ActiveReleaseId = next);
        await Refused();
        var path = PathFor(api, id);
        var stale = (await owner.GetFromJsonAsync<Status>(path))!;
        Assert.Equal(grant.GrantId, stale.ActiveGrantId);
        Assert.Null(stale.Offer);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(path + "?grantId=" + grant.GrantId)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(path, Approval(grant))).StatusCode);
        var current = await GrantAsync(owner, api, id);
        Assert.Equal(next, current.ReleaseId);
        Assert.NotEqual(grant.Digest, current.Digest);
    }

    [PostgresFact]
    public async Task Account_deletion_withdraws_and_scrubs_open_offers_in_a_surviving_team()
    {
        await using var api = await StartAsync();
        await using var server = Server(api);
        await using var host = server.WithWebHostBuilder(b => b.UseTestSubject(Owner));
        using var owner = host.CreateClient();
        var id = await SeedAsync(api);
        await GrantAsync(owner, api, id);
        await api.DbAsync(db => new PlayerDataEraser(db).EraseAsync(new PlayerDataScope(Owner, null, AccountDeleted: true)));
        var receipt = await api.DbAsync(db => db.RemixGrants.SingleAsync());
        Assert.NotNull(receipt.WithdrawnAt);
        Assert.Equal(("", ""), (receipt.Grantor, receipt.Credit));
    }

    [PostgresFact]
    public async Task Only_a_small_version_of_text_that_everybody_can_read_can_be_offered()
    {
        await using var api = await StartAsync();
        await using var server = Server(api);
        await using var host = server.WithWebHostBuilder(b => b.UseTestSubject(Owner));
        using var owner = host.CreateClient();
        using var guest = server.CreateClient();
        var id = await SeedAsync(api);
        var grant = await GrantAsync(owner, api, id);
        var review = "/api/remixes/" + grant.GrantId;
        Assert.DoesNotContain("unsent draft", await guest.GetStringAsync(review));

        async Task Refused(Func<AyrportDbContext, Task> change, Func<AyrportDbContext, Task> back)
        {
            await api.DbAsync(change);
            Assert.Null((await owner.GetFromJsonAsync<Status>(PathFor(api, id)))!.Offer);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(review)).StatusCode);
            await api.DbAsync(back);
            Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(review)).StatusCode);
        }
        IQueryable<ReleaseFileRecord> Notes(AyrportDbContext db) => db.ReleaseFiles.Where(f => f.Path == "notes.txt");
        // A second picture, too much text, and what only its maker may see: that the version has the files it was made from.
        await Refused(db => Notes(db).ExecuteUpdateAsync(set => set.SetProperty(f => f.Type, "image/png")),
            db => Notes(db).ExecuteUpdateAsync(set => set.SetProperty(f => f.Type, "text/plain")));
        await Refused(db => Notes(db).ExecuteUpdateAsync(set => set.SetProperty(f => f.Bytes, 3 * 1024 * 1024)),
            db => Notes(db).ExecuteUpdateAsync(set => set.SetProperty(f => f.Bytes, 10)));
        await Refused(db => db.WorkReleases.ExecuteUpdateAsync(set => set.SetProperty(r => r.SourceBytes, 5)),
            db => db.WorkReleases.ExecuteUpdateAsync(set => set.SetProperty(r => r.SourceBytes, 0)));
        // Another file than the one that was offered.
        var fingerprint = await api.DbAsync(db => db.WorkReleases.Select(r => r.Fingerprint).SingleAsync());
        await api.DbAsync(db => db.WorkReleases.ExecuteUpdateAsync(set => set.SetProperty(r => r.Fingerprint, new string('a', 64))));
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(review)).StatusCode);
        await api.DbAsync(db => db.WorkReleases.ExecuteUpdateAsync(set => set.SetProperty(r => r.Fingerprint, fingerprint)));
        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(review)).StatusCode);
    }
}
