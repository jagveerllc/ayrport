using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Delivery;
using Ayrport.Api.Remixes;
using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Ayrport.Tests.Media.GameMediaApi;

namespace Ayrport.Tests.Publishing;

public sealed class RemixGrantPostgresTests
{
    private const string Text = "Rain on the sill\nbecomes a river.";
    private const string Credit = "A. Author";
    private sealed record Status(Guid? ActiveGrantId, RemixOffer? Offer, string? SourcePreview);

    internal static AyrportApiFactory Server(GameMediaApi api) => new(new()
    {
        ["ConnectionStrings:Database"] = api.Services.GetRequiredService<IConfiguration>().GetConnectionString("Database"),
        ["Remixes:Enabled"] = "true", ["Projects:Enabled"] = "true",
        ["Storage:Mode"] = "local", ["Storage:Root"] = api.Root, ["Processing:Mode"] = "local",
        ["GameDelivery:Enabled"] = "true",
        ["Catalog:EnabledKinds:0"] = "game", ["Catalog:EnabledKinds:1"] = "poem"
    }) { Accounts = api.Accounts };

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string PathFor(GameMediaApi api, Guid id, string? workspace = null) =>
        $"/api/workspaces/{workspace ?? api.WorkspaceId}/games/{id}/remix";

    internal static Task<Guid> SeedAsync(GameMediaApi api, string kit = "artifact-v1", string? workspace = null) => api.DbAsync(async db =>
    {
        workspace ??= api.WorkspaceId;
        var id = await PlayableGames.SeedAsync(db, workspace, GameAudience.Public, title: "River");
        var release = await db.GameReleases.SingleAsync(r => r.GameId == id);
        release.ArtifactJson = new ArtifactProfile("read", ["poem"], [], [], []).ToJson();
        // Eligible artifacts routinely exceed the eight-file limit of the retired kits.
        var extra = Enumerable.Range(1, 9).Select(i => new { path = $"chapter-{i}.txt", text = $"Chapter {i}" }).ToArray();
        var files = new[] { new { path = "index.html", text = Text },
            new { path = "ayrport-game.json", text = release.ArtifactJson! } }.Concat(extra);
        var content = JsonSerializer.Serialize(new { kit, recipe = "static-v1", files });
        foreach (var file in extra)
            db.ReleaseFiles.Add(new ReleaseFileRecord
            {
                ReleaseId = release.Id, Path = file.path, Sha256 = Sha(file.text), Bytes = Encoding.UTF8.GetByteCount(file.text)
            });
        db.ProjectSources.Add(new ProjectSourceRecord
        {
            Id = release.Id, ReleaseId = release.Id, GameId = id, Revision = Guid.NewGuid(), Compiler = "static-v1/full",
            Content = content, Bytes = Encoding.UTF8.GetByteCount(content), InputSha256 = Sha(content),
            OutputSha256 = release.Sha256
        });
        var home = await db.ReleaseFiles.SingleAsync(f => f.ReleaseId == release.Id && f.Path == "index.html");
        home.Sha256 = Sha(Text);
        home.Bytes = Encoding.UTF8.GetByteCount(Text);
        db.ReleaseFiles.Add(new ReleaseFileRecord
        {
            ReleaseId = release.Id, Path = "ayrport-game.json", Sha256 = Sha(release.ArtifactJson),
            Bytes = Encoding.UTF8.GetByteCount(release.ArtifactJson)
        });
        var index = GameDeliveryConfig.LocalPath(api.Services, release.Id, "index.html");
        Directory.CreateDirectory(Path.GetDirectoryName(index)!);
        await File.WriteAllTextAsync(index, Text);
        const string secret = """{"secret":"unsent draft"}""";
        db.WorkDrafts.Add(new WorkDraftRecord
        {
            GameId = id, Revision = Guid.NewGuid(), Content = secret, Bytes = secret.Length, UpdatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        return id;
    });

    private static object Approval(RemixOffer offer, bool rightsConfirmed = true, string credit = Credit) =>
        new { offer.ReleaseId, offer.Digest, offer.TermsVersion, offer.Terms, credit, rightsConfirmed };

    internal static async Task<RemixOffer> GrantAsync(HttpClient owner, GameMediaApi api, Guid id, string? workspace = null)
    {
        var path = PathFor(api, id, workspace);
        var preview = await owner.GetFromJsonAsync<Status>(path);
        Assert.Null(preview!.ActiveGrantId);
        var offer = Assert.IsType<RemixOffer>(preview.Offer);
        Assert.DoesNotContain("unsent draft", preview.SourcePreview);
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
        Assert.Contains("Rain on the sill", preview.SourcePreview);
        var offer = preview.Offer!;
        Assert.Equal("All 11 text files of this web artifact", Assert.Single(offer.Components));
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
        async Task Change(Action<GameRecord> change) => await api.DbAsync(async db =>
        {
            change(await db.Games.SingleAsync(g => g.Id == id));
            await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(review)).StatusCode);
        await Change(g => g.CreatorSale = true);
        await Refused();
        await Change(g => { g.CreatorSale = false; g.CreatorTips = true; });
        await Refused();
        await Change(g => { g.CreatorTips = false; g.HiddenAt = DateTimeOffset.UtcNow; });
        await Refused();
        await Change(g => { g.HiddenAt = null; g.LiveSuitability = ContentRating.Mature; });
        await Refused();
        await Change(g => { g.LiveSuitability = ContentRating.General; g.Audience = GameAudience.Unlisted; });
        await Refused();
        await Change(g => { g.Audience = GameAudience.Public; g.IsPublished = false; });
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

        var next = Guid.NewGuid();
        await api.DbAsync(async db =>
        {
            var prior = await db.ProjectSources.SingleAsync(p => p.GameId == id);
            var stored = await db.GameReleases.SingleAsync(r => r.Id == prior.ReleaseId);
            var now = DateTimeOffset.UtcNow;
            var digest = Sha(prior.Content + "/repack");
            db.GameReleases.Add(new GameReleaseRecord
            {
                Id = next, GameId = id, IsValidated = true, ValidatedAt = now, CreatedAt = now, Sha256 = digest,
                StorageKey = $"releases/{next:N}", ArtifactJson = stored.ArtifactJson
            });
            db.ProjectSources.Add(new ProjectSourceRecord
            {
                Id = next, ReleaseId = next, GameId = id, Revision = Guid.NewGuid(), Compiler = prior.Compiler,
                Content = prior.Content, Bytes = prior.Bytes, InputSha256 = prior.InputSha256, OutputSha256 = digest
            });
            foreach (var file in await db.ReleaseFiles.Where(f => f.ReleaseId == stored.Id).ToArrayAsync())
                db.ReleaseFiles.Add(new ReleaseFileRecord { ReleaseId = next, Path = file.Path, Sha256 = file.Sha256, Bytes = file.Bytes });
            var index = GameDeliveryConfig.LocalPath(api.Services, next, "index.html");
            Directory.CreateDirectory(Path.GetDirectoryName(index)!);
            await File.WriteAllTextAsync(index, Text);
            await db.SaveChangesAsync();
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
    public async Task Game_manifest_requires_a_bound_buildable_snapshot_with_no_attachments()
    {
        await using var api = await StartAsync();
        await using var server = Server(api);
        await using var host = server.WithWebHostBuilder(b => b.UseTestSubject(Owner));
        using var owner = host.CreateClient();
        using var guest = server.CreateClient();

        var upload = await api.CreateGameAsync(GameAudience.Public, published: true);
        Assert.Null((await owner.GetFromJsonAsync<Status>(PathFor(api, upload)))!.Offer);
        foreach (var kit in new[] { "artifact-v1" })
        {
            var id = await SeedAsync(api, kit);
            var grant = await GrantAsync(owner, api, id);
            var preview = (await owner.GetFromJsonAsync<Status>(PathFor(api, id)))!;
            Assert.Contains(kit, preview.SourcePreview);
            Assert.DoesNotContain("privateBundle", preview.SourcePreview);
            var review = "/api/remixes/" + grant.GrantId;
            var json = await guest.GetStringAsync(review);
            foreach (var secret in new[] { "privateBundle", "unsent draft", "\"seed\":" }) Assert.DoesNotContain(secret, json);

            var project = await api.DbAsync(db => db.ProjectSources.SingleAsync(s => s.GameId == id));
            async Task Replace(string content, string compiler, string input) => await api.DbAsync(db =>
                db.ProjectSources.Where(s => s.GameId == id).ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.Content, content).SetProperty(s => s.InputSha256, input).SetProperty(s => s.Compiler, compiler)));
            var unrelated = JsonSerializer.Deserialize<System.Text.Json.Nodes.JsonObject>(project.Content)!;
            unrelated["files"]![0]!["text"] = "Mutated";
            await Replace(unrelated.ToJsonString(), project.Compiler, Sha(unrelated.ToJsonString()));
            Assert.Null((await owner.GetFromJsonAsync<Status>(PathFor(api, id)))!.Offer);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(review)).StatusCode);
            await Replace(project.Content, "web-v1/full", project.InputSha256);
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(review)).StatusCode);
            await Replace(project.Content, project.Compiler, new string('a', 64));
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(review)).StatusCode);
            var script = project.Content.Insert(project.Content.IndexOf('{') + 1, "\"script\": \"unapproved\",");
            await Replace(script, project.Compiler, Sha(script));
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(review)).StatusCode);
            await Replace(project.Content, project.Compiler, project.InputSha256);
            Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(review)).StatusCode);
            await api.DbAsync(async db =>
            {
                var file = Guid.NewGuid();
                db.WorkDraftFiles.Add(new WorkDraftFileRecord { Id = file, GameId = id, Sha256 = Sha("private"), Bytes = 7, Stored = true });
                db.ProjectSourceFiles.Add(new ProjectSourceFileRecord { SourceId = project.Id, FileId = file });
                await db.SaveChangesAsync();
            });
            Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(review)).StatusCode);
        }
    }
}
