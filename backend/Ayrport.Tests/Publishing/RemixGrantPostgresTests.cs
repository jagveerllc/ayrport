using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Delivery;
using Ayrport.Api.Remixes;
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
    private static string PathFor(GameMediaApi api, Guid id) => $"/api/workspaces/{api.WorkspaceId}/games/{id}/remix";

    internal static Task<Guid> SeedAsync(GameMediaApi api, string kit = "poem") => api.DbAsync(async db =>
    {
        var id = kit == "poem"
            ? await PlayableGames.PoemAsync(db, api.WorkspaceId, GameAudience.Public, "River",
                new EditionInput { Text = Text, Excerpt = "Rain" })
            : await PlayableGames.SeedAsync(db, api.WorkspaceId, GameAudience.Public);
        var release = await db.GameReleases.SingleAsync(r => r.GameId == id);
        if (kit == "poem")
        {
            release.Sha256 = Sha(release.NativeJson!);
            release.NativeBytes = Encoding.UTF8.GetByteCount(release.NativeJson!);
        }
        else
        {
            var content = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, kit[..^3] + "-starter.json"));
            db.ProjectSources.Add(new ProjectSourceRecord
            {
                Id = release.Id, ReleaseId = release.Id, GameId = id, Revision = Guid.NewGuid(), Compiler = kit + "/free",
                Content = content, Bytes = Encoding.UTF8.GetByteCount(content), InputSha256 = Sha(content),
                OutputSha256 = release.Sha256
            });
            var index = GameDeliveryConfig.LocalPath(api.Services, release.Id, "index.html");
            Directory.CreateDirectory(Path.GetDirectoryName(index)!);
            await File.WriteAllTextAsync(index, "<script>privateBundle()</script>");
        }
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

    internal static async Task<RemixOffer> GrantAsync(HttpClient owner, GameMediaApi api, Guid id)
    {
        var path = PathFor(api, id);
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
        Assert.Equal(Text, preview.SourcePreview);
        var offer = preview.Offer!;
        Assert.Equal("Poem text", Assert.Single(offer.Components));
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
}
