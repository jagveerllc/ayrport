using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Api.Startup;
using Ayrport.Domain.Access;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

/// <summary>A saved draft that its editor opens on an origin of its own, before it is a version.</summary>
public sealed class PrivateTestPostgresTests
{
    private static readonly byte[] Sound = [.. Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7))];

    [PostgresFact]
    public async Task A_player_can_seek_in_the_files_of_a_test_and_load_them_all_at_once()
    {
        await using var test = await Running.StartAsync();

        using var whole = await test.GetAsync("/sound.mp3");
        Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        Assert.Equal(Sound, await whole.Content.ReadAsByteArrayAsync());
        Assert.Equal("audio/mpeg", whole.Content.Headers.ContentType!.MediaType);
        Assert.Equal("bytes", Assert.Single(whole.Headers.AcceptRanges));

        using var part = await test.GetAsync("/sound.mp3", "bytes=1000-1999");
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(Sound[1000..2000], await part.Content.ReadAsByteArrayAsync());
        Assert.Equal("bytes 1000-1999/200000", part.Content.Headers.ContentRange!.ToString());
        using var end = await test.GetAsync("/sound.mp3", "bytes=-10");
        Assert.Equal(Sound[^10..], await end.Content.ReadAsByteArrayAsync());
        using var outside = await test.GetAsync("/sound.mp3", "bytes=200000-");
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, outside.StatusCode);
        using var text = await test.GetAsync("/index.html", "bytes=0-3");
        Assert.Equal("<h1>", await text.Content.ReadAsStringAsync());

        // A page asks for all its pictures and sounds together.
        var many = await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => test.GetAsync("/sound.mp3")));
        Assert.All(many, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));
        foreach (var answer in many) answer.Dispose();
    }

    [PostgresFact]
    public async Task The_session_of_a_test_belongs_to_its_host_alone()
    {
        await using var test = await Running.StartAsync();
        Assert.StartsWith("__Host-ayrport-test=", test.Cookie);
        Assert.Contains("; secure", test.SetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("domain=", test.SetCookie, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Says_that_it_is_unavailable_or_too_much_as_the_other_addresses_do()
    {
        await using var test = await Running.StartAsync(files: 3);
        using (var missing = await test.GetAsync("/missing.png")) Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        test.Accounts.Down = true;
        await TeamPeople.AssertProblemAsync(await test.GetAsync("/index.html"), HttpStatusCode.ServiceUnavailable, "accounts-unavailable");
        test.Accounts.Down = false;

        // Opening the session was the first of the three. A guess counts too, before the database is asked.
        using var refused = await test.GetAsync("/index.html", cookie: "__Host-ayrport-test=" + new string('a', 64));
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
    }

    private sealed class Running(WorkMediaApi api, WebApplicationFactory<Program> server, HttpClient client) : IAsyncDisposable
    {
        public string Cookie { get; private set; } = "";
        public string SetCookie { get; private set; } = "";
        public TestAccounts Accounts => api.Accounts;

        public static async Task<Running> StartAsync(int files = 1000)
        {
            var api = await WorkMediaApi.StartAsync(projects: true);
            var work = await api.CreateWorkAsync(WorkAudience.Team, published: false);
            var server = api.KeyServer(new()
            {
                ["Projects:Enabled"] = "true", ["WorkDelivery:Enabled"] = "true", ["WorkDelivery:Scheme"] = "https",
                ["WorkDelivery:RootDomain"] = "games.example.test", ["WorkDelivery:AppOrigin"] = "https://app.example.test"
            }).WithWebHostBuilder(builder => builder.UseTestSubject(WorkMediaApi.Owner).ConfigureTestServices(services =>
                services.AddSingleton(new SubjectRateLimits(files, 1, TimeSpan.FromHours(1)))));
            var client = server.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
            var running = new Running(api, server, client);

            var draft = $"/api/workspaces/{api.WorkspaceId}/works/{work}/draft";
            var sha = Convert.ToHexStringLower(SHA256.HashData(Sound));
            using (var stored = await client.PutAsync($"{draft}/files/{sha}", new ByteArrayContent(Sound)))
                Assert.Equal(HttpStatusCode.NoContent, stored.StatusCode);
            using var save = new HttpRequestMessage(HttpMethod.Put, draft)
            {
                Content = JsonContent.Create(new
                {
                    content = new
                    {
                        kit = "artifact-v1", recipe = "static-v1",
                        files = new object[] { new { path = "index.html", text = "<h1>Tide</h1>" }, new { path = "sound.mp3", sha256 = sha } }
                    },
                    files = new[] { sha }
                })
            };
            save.Headers.Add("If-Ayrport-Release-Revision", "1");
            using var saved = await client.SendAsync(save);
            Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
            var revision = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revision").GetGuid();
            using var begun = await client.PostAsJsonAsync($"/api/workspaces/{api.WorkspaceId}/works/{work}/builds",
                new { revision, releaseRevision = "1" });
            Assert.True(begun.IsSuccessStatusCode, await begun.Content.ReadAsStringAsync());
            var embed = new Uri((await begun.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("embedUrl").GetString()!);
            running.origin = embed.GetLeftPart(UriPartial.Authority);

            using var redeem = new HttpRequestMessage(HttpMethod.Post, running.origin + "/__session");
            redeem.Headers.Add("Origin", running.origin);
            redeem.Headers.Add("Ayrport-Test", embed.Fragment["#ticket=".Length..]);
            using var session = await client.SendAsync(redeem);
            Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);
            running.SetCookie = Assert.Single(session.Headers.GetValues("Set-Cookie"));
            running.Cookie = running.SetCookie.Split(';')[0];
            return running;
        }

        private string origin = "";

        public Task<HttpResponseMessage> GetAsync(string path, string? range = null, string? cookie = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, origin + path);
            request.Headers.Add("Cookie", cookie ?? Cookie);
            if (range is not null) request.Headers.Range = RangeHeaderValue.Parse(range);
            return client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await server.DisposeAsync();
            await api.DisposeAsync();
        }
    }
}
