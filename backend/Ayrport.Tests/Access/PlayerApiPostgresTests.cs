using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Tests.Retention;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Access;

/// <summary>
/// A player's way through the API: the launch that opens once, its address that has only the version it was made for, and their saves,
/// which stay theirs when the title is closed to them.
/// </summary>
public sealed class PlayerApiPostgresTests
{
    private const string Page = "<html><body>an isolated work</body></html>";

    private static Task<RetentionApi> StartAsync() => RetentionApi.StartAsync(new()
    {
        ["WorkDelivery:RootDomain"] = "games.localhost", ["WorkDelivery:Enabled"] = "true", ["WorkDelivery:Scheme"] = "http",
        ["WorkDelivery:Port"] = "80", ["WorkDelivery:AppOrigin"] = "http://localhost"
    });

    [PostgresFact]
    public async Task A_launch_opens_once_and_its_address_has_only_the_files_of_its_version_while_there_is_access()
    {
        await using var api = await StartAsync();
        var (work, release) = await api.WorkAsync(("index.html", Page));
        var size = Encoding.UTF8.GetByteCount(Page);
        using var started = await api.SendAsync(HttpMethod.Post, $"/api/works/{work}/launch", RetentionApi.Member,
            JsonContent.Create(new { }));
        Assert.True(started.IsSuccessStatusCode, await started.Content.ReadAsStringAsync());
        var launch = await started.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(release, launch.GetProperty("releaseId").GetGuid());
        var origin = launch.GetProperty("origin").GetString()!;
        Assert.Equal($"http://g-l{launch.GetProperty("launchId").GetGuid():N}.games.localhost:80", origin);
        var host = new Uri(origin).Host;
        var address = launch.GetProperty("address").GetString()!;
        LaunchedWork.AssertAddress(origin, address);

        async Task<HttpResponseMessage> Get(string path, string? cookie, string? at = null, HttpMethod? method = null,
            params (string Name, string Value)[] headers)
        {
            var request = new HttpRequestMessage(method ?? HttpMethod.Get, path) { Headers = { Host = at ?? host } };
            foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
            if (cookie is not null) request.Headers.TryAddWithoutValidation("Cookie", cookie);
            return await api.Client.SendAsync(request);
        }
        Task<HttpResponseMessage> Redeem(string at) => api.SendAsync(HttpMethod.Post, "/__ayr/any/session", null,
            JsonContent.Create(new { ticket = address.Split('#')[1] }), at);
        Task<long> Sent() => api.DbAsync(db => api.Services.SentAsync(db, api.WorkspaceId));

        // The first page runs only its own script, in the app's frame. Without its ticket nothing else answers there.
        var open = await Get("/__ayr/any/open", null);
        var policy = open.Headers.GetValues("Content-Security-Policy").Single();
        var script = (await open.Content.ReadAsStringAsync()).Split("<script>")[1].Split("</script>")[0];
        Assert.Contains($"script-src 'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)))}';", policy);
        Assert.Contains("frame-ancestors http://localhost;", policy);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/index.html", null)).StatusCode);

        var otherHost = $"g-l{Guid.NewGuid():N}.games.localhost";
        await TeamPeople.AssertProblemAsync(await Redeem(otherHost), HttpStatusCode.NotFound, "launch-expired");
        var redeemed = await Redeem(host);
        Assert.Equal(HttpStatusCode.OK, redeemed.StatusCode);
        var set = redeemed.Headers.GetValues("Set-Cookie").Single();
        Assert.StartsWith("ayrport-work=", set);
        Assert.DoesNotContain("domain=", set, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", set, StringComparison.OrdinalIgnoreCase);
        var cookie = set.Split(';')[0];
        await TeamPeople.AssertProblemAsync(await Redeem(host), HttpStatusCode.NotFound, "launch-expired");

        var file = await Get("/index.html", cookie);
        Assert.Equal((HttpStatusCode.OK, Page), (file.StatusCode, await file.Content.ReadAsStringAsync()));
        Assert.Contains("form-action 'none'; frame-ancestors 'self' http://localhost;",
            file.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/index.html", cookie, otherHost)).StatusCode);
        foreach (var path in new[] { "/api/config", "/robots.txt", "/sitemap.xml", "/health/live" })
            Assert.Equal(HttpStatusCode.NotFound, (await Get(path, cookie)).StatusCode);
        // Ayrport's worker sends the same token in a header, and that is what counts then.
        var token = (await redeemed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("session").GetString()!;
        Assert.Equal("ayrport-work=" + token, cookie);
        Assert.Equal(HttpStatusCode.OK, (await Get("/index.html", null, method: HttpMethod.Head, headers: ("Ayrport-Session", token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await Get("/index.html", cookie, headers: ("Ayrport-Session", new string('A', 43)))).StatusCode);
        // No worker of the work outlives its frame, and none of its pages opens outside of it.
        foreach (var header in new[] { ("Service-Worker", "script"), ("Sec-Fetch-Dest", "sharedworker"), ("Sec-Fetch-Dest", "document") })
            Assert.Equal(HttpStatusCode.NotFound, (await Get("/index.html", cookie, headers: header)).StatusCode);

        // What counts is what was sent: nothing for a HEAD, all of it when If-Range names another file, and else the range.
        Assert.Equal(size, await Sent());
        Assert.Equal(HttpStatusCode.OK, (await Get("/index.html", cookie, method: HttpMethod.Head)).StatusCode);
        Assert.Equal(size, await Sent());
        var tag = file.Headers.ETag!.Tag;
        foreach (var stale in new[] { "Wed, 21 Oct 2015 07:28:00 GMT", "\"stale\"", "W/" + tag })
            Assert.Equal(Page, await (await Get("/index.html", cookie, headers: [("Range", "bytes=0-0"), ("If-Range", stale)]))
                .Content.ReadAsStringAsync());
        Assert.Equal(4 * size, await Sent());
        var partial = await Get("/index.html", cookie, headers: [("Range", "bytes=0-0"), ("If-Range", tag)]);
        Assert.Equal((HttpStatusCode.PartialContent, Page[..1]), (partial.StatusCode, await partial.Content.ReadAsStringAsync()));
        Assert.Equal(4 * size + 1, await Sent());

        api.Lapse();
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/index.html", cookie)).StatusCode);
    }

    [PostgresFact]
    public async Task Saves_stay_with_the_player_when_the_title_is_closed_to_them()
    {
        await using var api = await StartAsync();
        var (work, _) = await api.WorkAsync();
        async Task<JsonElement> Ask(string service, object with, HttpStatusCode expected = HttpStatusCode.OK)
        {
            using var response = await api.SendAsync(HttpMethod.Post, $"/api/works/{work}/services", RetentionApi.Member,
                JsonContent.Create(new { service, with }));
            Assert.Equal(expected, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        async Task<long> Save(int level, long? revision) => (await Ask("saves.save", new { slot = "main", data = new { level }, revision }))
            .GetProperty("result").GetProperty("revision").GetInt64();
        async Task<JsonElement> Mine(string path) =>
            await (await api.GetAsync("/api/me/saves" + path, RetentionApi.Member)).Content.ReadFromJsonAsync<JsonElement>();
        Task<HttpResponseMessage> Delete(long revision) =>
            api.SendAsync(HttpMethod.Delete, $"/api/me/saves/{work}/main?revision={revision}", RetentionApi.Member);
        var first = await Save(1, null);
        var second = await Save(2, first);
        Assert.Equal(second, await Save(2, first));

        api.Lapse();

        var refused = await Ask("saves.load", new { slot = "main" }, HttpStatusCode.NotFound);
        Assert.Equal("unavailable", refused.GetProperty("code").GetString());
        var row = Assert.Single((await Mine("")).EnumerateArray());
        Assert.Equal((work, "Retained", "main", second), (row.GetProperty("workId").GetGuid(), row.GetProperty("workTitle").GetString(),
            row.GetProperty("slot").GetString(), row.GetProperty("revision").GetInt64()));
        var save = await Mine($"/{work}/main");
        Assert.Equal((2, second), (save.GetProperty("data").GetProperty("level").GetInt32(), save.GetProperty("revision").GetInt64()));
        // Only their own.
        await TeamPeople.AssertProblemAsync(await api.GetAsync($"/api/me/saves/{work}/main", RetentionApi.Owner), HttpStatusCode.NotFound,
            "save-not-found");

        await TeamPeople.AssertProblemAsync(await Delete(first), HttpStatusCode.Conflict, "conflict");
        Assert.Equal(HttpStatusCode.NoContent, (await Delete(second)).StatusCode);
        await TeamPeople.AssertProblemAsync(await Delete(second), HttpStatusCode.NotFound, "save-not-found");
        Assert.Empty((await Mine("")).EnumerateArray());
    }
}
