using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Access;

public sealed class PublicReleaseWorkflowPostgresTests
{
    [PostgresFact]
    public async Task A_version_is_live_at_once_and_a_hidden_title_closes_what_is_open()
    {
        await using var database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        var root = Directory.CreateTempSubdirectory("ayrport-release-");
        try
        {
            await using var app = new AyrportApiFactory(new()
            {
                ["ConnectionStrings:Database"] = database.ConnectionString, ["Storage:Mode"] = "local", ["Storage:Root"] = root.FullName,
                ["WorkDelivery:Enabled"] = "true", ["WorkDelivery:Scheme"] = "http", ["WorkDelivery:RootDomain"] = "games.localhost",
                ["WorkDelivery:AppOrigin"] = "http://localhost"
            }, configure: builder => builder.UseTestSubject("owner"));
            var workspaceId = app.Accounts!.Personal("owner");
            app.Accounts.Publish(workspaceId);
            using var client = app.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            await db.Database.MigrateAsync();
            const string oldPage = "<html>old version</html>", newPage = "<html>the new version</html>";
            var workId = await PlayableWorks.SeedAsync(db, workspaceId, WorkAudience.Public);
            var active = db.WorkReleases.Local.Single();
            var next = TestVersions.Release(workId, TestVersions.Says(version: "1.1.0"), at: active.CreatedAt.AddMinutes(1));
            db.WorkReleases.Add(next);
            db.ReleaseFiles.Local.Single().Bytes = oldPage.Length;
            db.ReleaseFiles.Add(TestVersions.File(next.Id, bytes: newPage.Length));
            await db.SaveChangesAsync();
            foreach (var (release, page) in new[] { (active, oldPage), (next, newPage) })
            {
                Directory.CreateDirectory(Path.Combine(root.FullName, release.StorageKey));
                await File.WriteAllTextAsync(Path.Combine(root.FullName, release.StorageKey, "index.html"), page);
            }
            var studio = $"/api/workspaces/{workspaceId}/works/{workId}";
            var title = $"/api/works/{workId}";

            var releases = (await client.GetFromJsonAsync<JsonElement[]>(studio + "/releases"))!;
            Assert.Equal([(next.Id, "1.1.0", newPage.Length), (active.Id, "1.0.0", oldPage.Length)], releases.Select(release =>
                (release.GetProperty("id").GetGuid(), release.GetProperty("version").GetString()!,
                release.GetProperty("bytes").GetInt32())));

            var before = await OpenAsync(client, title);
            Assert.Equal(oldPage, await ReadAsync(client, before));
            using (var activated = await client.PutAsJsonAsync(studio + "/active-release", new { releaseId = next.Id }))
            {
                var answer = await activated.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal((next.Id, true), (answer.GetProperty("releaseId").GetGuid(), answer.GetProperty("isPublished").GetBoolean()));
            }
            var file = (await client.GetFromJsonAsync<JsonElement>(title)).GetProperty("file");
            Assert.Equal("1.1.0", file.GetProperty("version").GetString());
            // What is open goes on with the version that it began with.
            Assert.Equal(oldPage, await ReadAsync(client, before));
            var after = await OpenAsync(client, title);
            Assert.Equal(newPage, await ReadAsync(client, after));

            // A browser keeps both, and neither opens the other's files.
            Assert.NotEqual(before.Origin, after.Origin);
            var jar = new CookieContainer();
            foreach (var (origin, cookie) in new[] { before, after })
                // Browsers trust *.localhost as they do HTTPS. This jar keeps a Secure cookie back unless the address says so.
                jar.SetCookies(new Uri(origin.Replace("http:", "https:")), cookie);
            foreach (var ((origin, _), page) in new[] { (before, oldPage), (after, newPage) })
                Assert.Equal(page, await ReadAsync(client, (origin, jar.GetCookieHeader(new Uri(origin.Replace("http:", "https:"))))));
            foreach (var mixed in new[] { (before.Origin, after.Cookie), (after.Origin, before.Cookie) })
                Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(client, mixed)).StatusCode);

            var head = await GetAsync(client, after, HttpMethod.Head);
            Assert.Equal((HttpStatusCode.OK, newPage.Length), (head.StatusCode, head.Content.Headers.ContentLength));
            var part = await GetAsync(client, after, range: new(0, 4));
            Assert.Equal((HttpStatusCode.PartialContent, newPage[..5]), (part.StatusCode, await part.Content.ReadAsStringAsync()));
            Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, (await GetAsync(client, after, range: new(999, 1000))).StatusCode);

            await app.Services.DecideAsync("title", workId, hidden: true);
            foreach (var open in new[] { before, after }) Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(client, open)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(title)).StatusCode);
            var hidden = await db.Works.AsNoTracking().SingleAsync();
            Assert.NotNull(hidden.HiddenAt);
            Assert.True(hidden.IsPublished);
            await TeamPeople.AssertProblemAsync(await client.PutAsJsonAsync(studio + "/publication", PublicationBody.For(hidden)),
                HttpStatusCode.Conflict, "title-hidden");

            // Shown again, it is as its publisher left it, and what was open goes on.
            await app.Services.DecideAsync("title", workId, hidden: false);
            Assert.Equal(oldPage, await ReadAsync(client, before));
            Assert.Equal(newPage, await ReadAsync(client, await OpenAsync(client, title)));
        }
        finally { root.Delete(recursive: true); }
    }

    /// <summary>A launch: where its files are, and the cookie that opens them there.</summary>
    private static async Task<(string Origin, string Cookie)> OpenAsync(HttpClient client, string title)
    {
        using var launched = await client.PostAsync(title + "/launch", null);
        Assert.True(launched.IsSuccessStatusCode, await launched.Content.ReadAsStringAsync());
        var launch = await launched.Content.ReadFromJsonAsync<JsonElement>();
        var origin = launch.GetProperty("origin").GetString()!;
        var ticket = new Uri(launch.GetProperty("address").GetString()!).Fragment[1..];
        using var session = await client.PostAsJsonAsync(origin + "/__ayr/session", new { ticket });
        Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);
        return (origin, Assert.Single(session.Headers.GetValues("Set-Cookie")));
    }

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, (string Origin, string Cookie) launch, HttpMethod? method = null,
        RangeHeaderValue? range = null)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, launch.Origin + "/index.html") { Headers = { Range = range } };
        request.Headers.Add("Cookie", launch.Cookie.Split(';')[0]);
        return client.SendAsync(request);
    }

    private static async Task<string> ReadAsync(HttpClient client, (string Origin, string Cookie) launch)
    {
        using var file = await GetAsync(client, launch);
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        return await file.Content.ReadAsStringAsync();
    }
}
