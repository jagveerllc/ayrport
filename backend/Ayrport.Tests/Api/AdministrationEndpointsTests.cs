using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Application.Access;
using Ayrport.Application.Jams;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Ayrport.Tests.Api;

public sealed partial class AdministrationEndpointsTests
{
    private const string Root = "/internal/administration/v1";
    private const string Titles = Root + "/resources/titles";
    private const string Operator = "curator";
    private const string Instance = "ayrport";
    private readonly byte[] key = RandomNumberGenerator.GetBytes(64);
    private static readonly byte[] Manifest = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,
        "Api/Fixtures/administration-manifest.json"));

    private Dictionary<string, string?> Settings() => new()
    {
        ["Administration:Enabled"] = "true", ["Administration:Subjects:0"] = Operator,
        ["Administration:SigningKey"] = Convert.ToBase64String(key),
        ["Operator:Subjects:0"] = "legacy"
    };

    private HttpRequestMessage Request(string path, string capability, string subject = Operator, byte[]? payload = null,
        Guid? requestId = null, int age = 0, int lifetime = 45, string instance = Instance, string? audience = null,
        string issuer = "administration", string client = "administration", byte[]? signingKey = null,
        string algorithm = SecurityAlgorithms.HmacSha256, bool pinManifest = true, string? manifestDigest = null)
    {
        var now = DateTime.UtcNow.AddSeconds(-age);
        var claims = new Dictionary<string, object>
        {
            ["azp"] = client, ["sub"] = subject, ["instance"] = instance,
            ["capability"] = capability, ["jti"] = Guid.NewGuid().ToString("D")
        };
        var result = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, path);
        if (pinManifest && capability != "manifest")
            claims["manifest_sha256"] = manifestDigest ?? Convert.ToHexStringLower(SHA256.HashData(Manifest));
        if (payload != null)
        {
            claims["request_id"] = requestId!.Value.ToString("D");
            claims["body_sha256"] = Convert.ToHexStringLower(SHA256.HashData(payload));
            result.Content = JsonBytes(payload);
        }
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer, Audience = audience ?? "administration:" + Instance,
            IssuedAt = now, NotBefore = now, Expires = now.AddSeconds(lifetime), Claims = claims,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(signingKey ?? key), algorithm)
        });
        result.Headers.Authorization = new("Bearer", token);
        return result;
    }

    private static ByteArrayContent JsonBytes(byte[] bytes) => new(bytes) { Headers = { ContentType = new("application/json") } };

    [Fact]
    public async Task Disabled_by_default_and_incomplete_configuration_never_falls_back()
    {
        await using var disabled = new AyrportApiFactory();
        using var client = disabled.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Root + "/manifest")).StatusCode);

        foreach (var field in new[] { "SigningKey", "Subjects:0" })
        {
            var invalid = Settings();
            invalid["Administration:" + field] = field == "SigningKey" ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(31)) : "";
            await using var faulty = new AyrportApiFactory(invalid);
            var error = Assert.ThrowsAny<Exception>(() => faulty.CreateClient());
            Assert.Contains("Administration:", error.ToString());
        }
    }

    [Fact]
    public async Task Manifest_matches_pinned_bytes_and_checks_the_signed_operation_and_operator()
    {
        const string path = Root + "/manifest";
        await using var factory = new AyrportApiFactory(Settings());
        using var client = factory.CreateClient();
        var response = await client.SendAsync(Request(path, "manifest"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Manifest, await response.Content.ReadAsByteArrayAsync());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var services = scope.ServiceProvider;
            Assert.True(services.GetRequiredService<OperatorOptions>().IsOperator("legacy"), "they still open hidden titles");
            Assert.True(services.GetRequiredService<JamManagers>().Include("legacy"), "jams weren't delegated");
            var admission = services.GetRequiredService<AdministrationAccess>();
            Assert.False(await admission.AdmitsAsync(Operator, "titles.feature", CancellationToken.None));
            Assert.False(await admission.AdmitsAsync(Operator, "jams.create", CancellationToken.None));
        }

        foreach (var denied in new[]
        {
            new HttpRequestMessage(HttpMethod.Get, path), Request(path, "manifest", signingKey: RandomNumberGenerator.GetBytes(64)),
            Request(path, "manifest", lifetime: 90), Request(path, "manifest", age: 70), Request(path, "manifest", age: -30),
            Request(path, "manifest", audience: "administration:other"), Request(path, "manifest", instance: "other"),
            Request(path, "manifest", issuer: "other"), Request(path, "manifest", client: "other"),
            Request(path, "manifest", algorithm: SecurityAlgorithms.HmacSha512)
        })
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(denied)).StatusCode);
        foreach (var denied in new[]
        {
            Request(path, "titles.read"), Request(path, "manifest", subject: "legacy"),
            Request(Titles, "manifest"), Request(Titles, "titles.read", subject: "other"),
            Request(Titles, "titles.read", pinManifest: false), Request(Titles, "titles.read", manifestDigest: new string('0', 64))
        })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(denied)).StatusCode);
        var browser = Request(path, "manifest");
        browser.Headers.Add("Origin", "https://browser.example");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(browser)).StatusCode);
        using var signedIn = new AyrportApiFactory(Settings(), configure: b => b.UseTestSubject("legacy", []));
        Assert.Equal(HttpStatusCode.Unauthorized, (await signedIn.CreateClient().GetAsync(path)).StatusCode);
    }

    private Task<TeamPeople> StartAsync(bool publicAccess = true, bool jams = false) => TeamPeople.CreateAsync((connection, subject, claims) =>
    {
        var settings = Settings();
        settings["Administration:JamsEnabled"] = jams.ToString();
        settings["Features:publicAccess"] = publicAccess.ToString();
        settings["ConnectionStrings:Database"] = connection;
        return new AyrportApiFactory(settings, configure: builder => builder.UseTestSubject(subject, claims));
    });

    private async Task<ListPage<SelectionItem>> ListAsync(HttpClient client, string filter = "?q=")
    {
        var response = await client.SendAsync(Request(Titles + filter, "titles.read"));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ListPage<SelectionItem>>())!;
    }

    private HttpRequestMessage Select(SelectionItem row, Guid id, string action = "feature", string reason = "Seasonal rotation",
        string? capability = null, string subject = Operator, Guid? bodyId = null, bool pinManifest = true) =>
        Request(Titles + "/actions/" + action, capability ?? "titles." + action, subject, JsonSerializer.SerializeToUtf8Bytes(
            new { itemId = row.Id, revision = row.Revision, reason, requestId = bodyId ?? id }), id, pinManifest: pinManifest);

    [PostgresFact]
    public async Task Only_the_delegated_operator_can_select_once_then_retract_even_when_hidden()
    {
        await using var people = await StartAsync();
        using var client = people.Anonymous();
        using var legacy = people.As("legacy");
        await using var db = people.Db();
        var workspace = people.Accounts.Team("works", "editor");
        people.Accounts.Publish(workspace);
        var title = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Snow day",
            change: says => says with { Previews = [TestVersions.Challenge("sled"), TestVersions.Challenge("skates", "Not shown")] });
        var release = db.WorkReleases.Local.Single();
        db.Previews.Local.Single(preview => preview.Name == "skates").HiddenAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        var story = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "Spring",
            change: TestVersions.Kind("read", "story"));
        await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: "No picture");
        var mature = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public,
            rating: new(ContentRating.ForAdults, ["Injury"]));
        var team = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Team);
        foreach (var id in new[] { title, story, mature, team }) await PlayableWorks.PictureAsync(db, id);

        var path = $"/api/works/{title}";
        Assert.Null((await legacy.GetFromJsonAsync<WorkView>(path))!.Featured);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await legacy.PutAsync(path + "/featured", null)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await legacy.DeleteAsync(path + "/featured")).StatusCode);
        Assert.Equal(new[] { title, story }.Order(), (await ListAsync(client)).Items.Select(row => row.Id).Order());
        var row = Assert.Single((await ListAsync(client, "?q=SnOW")).Items);
        Assert.Equal(title, row.Id);
        // Which exact version it is, and what of it anybody can open.
        Assert.Contains($"{release.Version} ({release.Id})", row.Values["status"]);
        Assert.Contains(release.Fingerprint, row.Values["status"]);
        Assert.Contains("sled", row.Values["status"]);
        Assert.DoesNotContain("skates", row.Values["status"]);
        Assert.Equal(["feature"], row.Actions);
        var requestId = Guid.NewGuid();
        var tampered = Select(row, requestId);
        tampered.Content = JsonBytes("{}"u8.ToArray());
        foreach (var bad in new[]
        {
            tampered, Select(row, requestId, bodyId: Guid.NewGuid()), Select(row, requestId, pinManifest: false),
            Select(row, requestId, capability: "titles.unfeature"), Select(row, requestId, subject: "legacy")
        })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(bad)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(Select(row, requestId, reason: new string('a', 501)))).StatusCode);
        Assert.False(await db.Works.AnyAsync(g => g.IsFeatured));
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.SendAsync(Select(row with { Id = team }, Guid.NewGuid()))).StatusCode);
        people.Accounts.Publish(workspace, DateTimeOffset.UtcNow.AddDays(-1));
        await TeamPeople.AssertProblemAsync(await client.SendAsync(Select(row, requestId)),
            HttpStatusCode.Conflict, "not-featurable");
        people.Accounts.Publish(workspace);

        var writes = await Task.WhenAll(client.SendAsync(Select(row, requestId)), client.SendAsync(Select(row, requestId)));
        foreach (var write in writes) Assert.Equal(HttpStatusCode.OK, write.StatusCode);
        var receipt = await writes[0].Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(requestId, receipt.GetProperty("requestId").GetGuid());
        Assert.Equal("applied", receipt.GetProperty("status").GetString());
        Assert.Equal(await writes[0].Content.ReadAsStringAsync(), await writes[1].Content.ReadAsStringAsync());
        Assert.Equal(1, await db.FeatureReceipts.CountAsync());
        var chosen = Assert.Single((await ListAsync(client, "?q=Snow")).Items);
        Assert.Equal(["unfeature"], chosen.Actions);
        Assert.Equal(receipt.GetProperty("revision").GetString(), chosen.Revision);
        Assert.NotEqual(row.Revision, chosen.Revision);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(Select(row, Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(Select(row, requestId, reason: "Changed"))).StatusCode);
        Assert.True(await db.Works.AnyAsync(g => g.Id == title && g.IsFeatured));
        Assert.Equal(title, Assert.Single((await ListAsync(client, "?view=featured")).Items).Id);
        Assert.Equal(story, Assert.Single((await ListAsync(client, "?view=available")).Items).Id);

        await db.Works.Where(g => g.Id == title).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Empty((await ListAsync(client, "?q=Snow")).Items);
        var hidden = (await ListAsync(client)).Items.Single(x => x.Id == title);
        Assert.Equal("Unavailable title", hidden.Values["title"]);
        Assert.Empty(hidden.Values["maker"]);
        Assert.DoesNotContain(release.Id.ToString(), hidden.Values["status"]);
        Assert.DoesNotContain(release.Fingerprint, hidden.Values["status"]);
        Assert.Equal(["unfeature"], hidden.Actions);
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(Select(chosen, Guid.NewGuid(), "unfeature"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Select(hidden, Guid.NewGuid(), "unfeature"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Select(row, requestId))).StatusCode);
        Assert.False(await db.Works.AnyAsync(g => g.IsFeatured));
        Assert.Equal(2, await db.FeatureReceipts.CountAsync());

        var now = DateTimeOffset.UtcNow;
        db.DeletedAccounts.Add(new DeletedAccount { Subject = Operator, EventId = 1, DeletedAt = now, RecordedAt = now });
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(Select(row, requestId))).StatusCode);
    }

    [PostgresFact]
    public async Task Private_admission_is_checked_again_for_manifest_list_withdrawal_and_retry()
    {
        await using var people = await StartAsync(publicAccess: false);
        using var client = people.Anonymous();
        await using var db = people.Db();
        var workspace = people.Accounts.Team("works", "editor");
        people.Accounts.Publish(workspace);
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
        await PlayableWorks.PictureAsync(db, work);
        var row = Assert.Single((await ListAsync(client)).Items);
        var requestId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Select(row, requestId))).StatusCode);
        await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(s => s.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow));
        var hidden = Assert.Single((await ListAsync(client)).Items);
        var personal = Assert.Single(await people.Accounts.ListAsync(Operator));
        people.Accounts.Delete(personal.Id);
        using var removed = people.As(Operator);
        using var report = await removed.PostAsJsonAsync("/api/reports", new { kind = "profile", id = "member" });
        Assert.Equal(HttpStatusCode.NotFound, report.StatusCode);
        Assert.True(report.Headers.CacheControl?.NoStore);
        foreach (var denied in new[]
        {
            Request(Root + "/manifest", "manifest"), Request(Titles, "titles.read"),
            Select(hidden, Guid.NewGuid(), "unfeature"), Select(row, requestId)
        })
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(denied)).StatusCode);
        Assert.True(await db.Works.AnyAsync(g => g.IsFeatured));

        people.Accounts.Join(workspace, Operator, WorkspaceRole.Member);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Select(hidden, Guid.NewGuid(), "unfeature"))).StatusCode);
        Assert.False(await db.Works.AnyAsync(g => g.IsFeatured));
    }

    [PostgresFact]
    public async Task Pagination_is_stable_and_only_one_operator_can_apply_the_same_revision()
    {
        await using var people = await StartAsync();
        using var client = people.Anonymous();
        await using var db = people.Db();
        var workspace = people.Accounts.Team("works", "editor");
        people.Accounts.Publish(workspace);
        for (var i = 1; i <= 26; i++)
        {
            var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public, title: $"Game {i}");
            await PlayableWorks.PictureAsync(db, work);
        }
        var first = await ListAsync(client);
        Assert.Equal(25, first.Items.Count);
        Assert.NotNull(first.NextCursor);
        var second = await ListAsync(client, $"?cursor={first.NextCursor}");
        var last = Assert.Single(second.Items);
        Assert.Null(second.NextCursor);
        Assert.DoesNotContain(last.Id, first.Items.Select(row => row.Id));
        Assert.Empty((await ListAsync(client, "?q=%25")).Items);
        foreach (var query in new[] { "?cursor=bad", "?view=other", "?q=" + new string('a', 101) })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(Request(Titles + query, "titles.read"))).StatusCode);

        var writes = await Task.WhenAll(client.SendAsync(Select(last, Guid.NewGuid())),
            client.SendAsync(Select(last, Guid.NewGuid())));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], writes.Select(w => w.StatusCode).Order());
        Assert.Equal(1, await db.FeatureReceipts.CountAsync());
    }
}
