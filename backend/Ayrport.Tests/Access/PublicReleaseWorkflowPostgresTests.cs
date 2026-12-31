using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Startup;
using Ayrport.Api.Storage;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.Database;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Access;

public sealed class PublicReleaseWorkflowPostgresTests
{
    [PostgresFact]
    public async Task Validated_release_activates_immediately_and_hiding_blocks_both_launches()
    {
        var connection = PostgresFactAttribute.ServerConnectionString;
        await using (var migration = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(connection).Options))
            await migration.Database.MigrateAsync();

        var accounts = new TestAccounts();
        var workspaceId = accounts.Personal("release-owner");
        accounts.Publish(workspaceId);
        var workId = Guid.NewGuid();
        var activeId = Guid.NewGuid();
        var candidateId = Guid.NewGuid();
        var scratch = Path.Combine(Path.GetTempPath(), "ayrport-release-test-" + Guid.NewGuid().ToString("N"));
        var oldHtml = "<html>old release</html>";
        var candidateHtml = "<html>new candidate</html>";
        Directory.CreateDirectory(Path.Combine(scratch, "releases", activeId.ToString("N")));
        Directory.CreateDirectory(Path.Combine(scratch, "releases", candidateId.ToString("N")));
        await File.WriteAllTextAsync(Path.Combine(scratch, "releases", activeId.ToString("N"),
            "index.html"), oldHtml);
        await File.WriteAllTextAsync(Path.Combine(scratch, "releases", candidateId.ToString("N"),
            "index.html"), candidateHtml);
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseTestAccounts(accounts);
            builder.UseTestSubject("release-owner");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Database"] = connection,
                    ["Database:Migrate"] = "skip",
                    ["Storage:Mode"] = "local",
                    ["Storage:Root"] = scratch,
                    ["Processing:Mode"] = "disabled",
                    ["WorkDelivery:RootDomain"] = "games.localhost",
                    ["WorkDelivery:Enabled"] = "true",
                    ["WorkDelivery:Scheme"] = "http",
                    ["WorkDelivery:AppOrigin"] = "http://localhost"
                }));
            builder.ConfigureServices(services => services.AddSingleton<StoragePaths>());
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false
        });
        Assert.Equal(connection,
            factory.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        Assert.Equal(new Npgsql.NpgsqlConnectionStringBuilder(connection).Database,
            db.Database.GetDbConnection().Database);
        var now = DateTimeOffset.UtcNow;
        db.Works.Add(new WorkRecord
        {
            Id = workId, WorkspaceId = workspaceId,
            Slug = "release-" + workId.ToString("N"),
            Title = "Release workflow test", Description = "Test",
            Audience = WorkAudience.Public, IsPublished = true,
            ActiveReleaseId = activeId, MetadataRevision = 1,
            CreatedAt = now, UpdatedAt = now
        });
        var oldSha = new string('a', 64);
        var newSha = new string('b', 64);
        db.WorkReleases.AddRange(
            new WorkReleaseRecord
            {
                ArtifactJson = Ayrport.Application.Works.ArtifactOutput.DefaultManifest,
                Id = activeId, WorkId = workId, Sha256 = oldSha,
                StorageKey = "releases/old", IsValidated = true,
                CreatedAt = now.AddMinutes(-1), ValidatedAt = now.AddMinutes(-1)
            },
            new WorkReleaseRecord
            {
                ArtifactJson = Ayrport.Application.Works.ArtifactOutput.DefaultManifest,
                Id = candidateId, WorkId = workId, Sha256 = newSha,
                StorageKey = "releases/new", IsValidated = true,
                CreatedAt = now, ValidatedAt = now
            });
        db.ReleaseFiles.AddRange(
            new ReleaseFileRecord { ReleaseId = activeId, Path = "index.html",
                Bytes = Encoding.UTF8.GetByteCount(oldHtml),
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(oldHtml))) },
            new ReleaseFileRecord { ReleaseId = candidateId, Path = "index.html",
                Bytes = Encoding.UTF8.GetByteCount(candidateHtml),
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(candidateHtml))) });
        await db.SaveChangesAsync();

        var studioBase = $"/api/workspaces/{workspaceId}/works/{workId}";
        try
        {
            var releases = await client.GetAsync(studioBase + "/releases");
            Assert.Equal(HttpStatusCode.OK, releases.StatusCode);
            using (var body = JsonDocument.Parse(await releases.Content.ReadAsStringAsync()))
            {
                var rows = body.RootElement.EnumerateArray().ToArray();
                Assert.Equal(2, rows.Length);
                Assert.Equal(candidateId.ToString(), rows[0].GetProperty("id").GetString());
                Assert.False(rows[0].TryGetProperty("reviewStatus", out _));
                Assert.Equal(Encoding.UTF8.GetByteCount(candidateHtml),
                    rows[0].GetProperty("bytes").GetInt64());
                Assert.Equal(activeId, rows[1].GetProperty("id").GetGuid());
            }

            Assert.Equal(activeId, (await db.Works.AsNoTracking().SingleAsync(g => g.Id == workId)).ActiveReleaseId);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/works/{workId}")).StatusCode);

            var publicLaunch = await client.PostAsync($"/api/works/{workId}/launch", null);
            Assert.True(publicLaunch.StatusCode == HttpStatusCode.OK,
                await publicLaunch.Content.ReadAsStringAsync());
            using var publicLaunchBody = JsonDocument.Parse(await publicLaunch.Content.ReadAsStringAsync());
            var publicTicket = publicLaunchBody.RootElement.GetProperty("embedUrl")
                .GetString()!.Split("#ticket=", 2)[1];
            var workHost = new Uri(publicLaunchBody.RootElement.GetProperty("contentOrigin").GetString()!).Host;
            var publicRedeem = await RedeemAsync(client, workHost, publicTicket);
            Assert.Equal(HttpStatusCode.NoContent, publicRedeem.StatusCode);
            var publicCookie = publicRedeem.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
            Assert.Equal(oldHtml, await (await WorkGetAsync(client, workHost, publicCookie))
                .Content.ReadAsStringAsync());

            var activate = await client.PutAsJsonAsync(studioBase + "/active-release",
                new { releaseId = candidateId });
            Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
            using (var activeBody = JsonDocument.Parse(await activate.Content.ReadAsStringAsync()))
            {
                Assert.Equal(candidateId, activeBody.RootElement.GetProperty("releaseId").GetGuid());
                Assert.True(activeBody.RootElement.GetProperty("isPublished").GetBoolean());
                Assert.False(activeBody.RootElement.TryGetProperty("publicReviewApproved", out _));
            }
            Assert.Equal(candidateId,
                (await db.Works.AsNoTracking().SingleAsync(g => g.Id == workId)).ActiveReleaseId);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/works/{workId}")).StatusCode);
            // A launch keeps the validated release it started with.
            Assert.Equal(oldHtml, await (await WorkGetAsync(client, workHost, publicCookie))
                .Content.ReadAsStringAsync());

            var candidateLaunch = await client.PostAsync($"/api/works/{workId}/launch", null);
            Assert.Equal(HttpStatusCode.OK, candidateLaunch.StatusCode);
            using var candidateLaunchBody = JsonDocument.Parse(
                await candidateLaunch.Content.ReadAsStringAsync());
            var candidateTicket = candidateLaunchBody.RootElement.GetProperty("embedUrl")
                .GetString()!.Split("#ticket=", 2)[1];
            var candidateHost = new Uri(candidateLaunchBody.RootElement.GetProperty("contentOrigin").GetString()!).Host;
            Assert.NotEqual(workHost, candidateHost);
            var candidateRedeem = await RedeemAsync(client, candidateHost, candidateTicket);
            Assert.Equal(HttpStatusCode.NoContent, candidateRedeem.StatusCode);
            var candidateCookie = candidateRedeem.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
            Assert.Equal(candidateHtml,
                await (await WorkGetAsync(client, candidateHost, candidateCookie)).Content.ReadAsStringAsync());

            // A browser cookie jar must retain both launches. Previously the second
            // Set-Cookie silently replaced the normal play session on the same origin.
            var cookies = new CookieContainer();
            // Browsers trust *.localhost as they do HTTPS. This jar keeps a Secure cookie back unless the address says so.
            var publicOrigin = new Uri("https://" + workHost);
            var candidateOrigin = new Uri("https://" + candidateHost);
            cookies.SetCookies(publicOrigin, publicRedeem.Headers.GetValues("Set-Cookie").Single());
            cookies.SetCookies(candidateOrigin, candidateRedeem.Headers.GetValues("Set-Cookie").Single());
            Assert.Equal(oldHtml, await (await WorkGetAsync(client, workHost,
                cookies.GetCookieHeader(publicOrigin))).Content.ReadAsStringAsync());
            Assert.Equal(candidateHtml, await (await WorkGetAsync(client, candidateHost,
                cookies.GetCookieHeader(candidateOrigin))).Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.NotFound,
                (await WorkGetAsync(client, workHost, candidateCookie)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await WorkGetAsync(client, candidateHost, publicCookie)).StatusCode);

            var head = WorkRequest(HttpMethod.Head, candidateHost, candidateCookie);
            var headResponse = await client.SendAsync(head);
            Assert.Equal(HttpStatusCode.OK, headResponse.StatusCode);
            Assert.Equal(Encoding.UTF8.GetByteCount(candidateHtml),
                headResponse.Content.Headers.ContentLength);
            var ranged = WorkRequest(HttpMethod.Get, candidateHost, candidateCookie);
            ranged.Headers.Range = new RangeHeaderValue(0, 4);
            var rangedResponse = await client.SendAsync(ranged);
            Assert.Equal(HttpStatusCode.PartialContent, rangedResponse.StatusCode);
            Assert.Equal(candidateHtml[..5], await rangedResponse.Content.ReadAsStringAsync());
            var invalidRange = WorkRequest(HttpMethod.Get, candidateHost, candidateCookie);
            invalidRange.Headers.Range = new RangeHeaderValue(999, 1000);
            Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable,
                (await client.SendAsync(invalidRange)).StatusCode);

            await factory.Services.DecideAsync("title", workId, hidden: true);
            Assert.Equal(HttpStatusCode.NotFound,
                (await WorkGetAsync(client, candidateHost, candidateCookie)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await WorkGetAsync(client, workHost, publicCookie)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await client.GetAsync($"/api/works/{workId}")).StatusCode);
            var hiddenWork = await db.Works.AsNoTracking().SingleAsync(g => g.Id == workId);
            Assert.NotNull(hiddenWork.HiddenAt);
            Assert.True(hiddenWork.IsPublished);
            var blocked = await client.PutAsJsonAsync(studioBase + "/publication", PublicationBody.For(hiddenWork));
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
            Assert.Equal("title-hidden",
                (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            await factory.Services.DecideAsync("title", workId, hidden: false);

            // Shown again, the work is as its publisher left it, open sessions included.
            Assert.Equal(HttpStatusCode.OK,
                (await WorkGetAsync(client, workHost, publicCookie)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/works/{workId}")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/works/{workId}/launch", null)).StatusCode);
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Works.Where(g => g.Id == workId).ExecuteDeleteAsync();
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static HttpRequestMessage WorkRequest(HttpMethod method, string host, string cookie)
    {
        var request = new HttpRequestMessage(method, "/index.html");
        request.Headers.Host = host;
        request.Headers.TryAddWithoutValidation("Cookie", cookie);
        return request;
    }

    private static Task<HttpResponseMessage> WorkGetAsync(HttpClient client, string host,
        string cookie) => client.SendAsync(WorkRequest(HttpMethod.Get, host, cookie));

    private static Task<HttpResponseMessage> RedeemAsync(HttpClient client, string host,
        string ticket)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/__session")
        {
            Content = JsonContent.Create(new { ticket })
        };
        request.Headers.Host = host;
        return client.SendAsync(request);
    }
}
