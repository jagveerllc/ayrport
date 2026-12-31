using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Delivery;
using Ayrport.Api.Storage;
using Ayrport.Application.Delivery;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Access;

/// <summary>Only operator-pinned bytes can leave the private per-launch origin.</summary>
public sealed class SharedLibraryDeliveryTests : IDisposable
{
    private const string Origin = "http://shared.games.ayrport.localhost:5084";
    private static readonly byte[] Engine = Encoding.UTF8.GetBytes(new string('W', 16_384));
    private static readonly byte[] Script = "export const scene = 1;"u8.ToArray();
    private static string Digest(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    private static readonly string EngineUrl = $"{Origin}/_shared/{Digest(Engine)}/library.wasm";
    private static readonly string ScriptUrl = $"{Origin}/_shared/{Digest(Script)}/library.js";
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("ayrport-shared-");

    public void Dispose() => root.Delete(recursive: true);

    private AyrportApiFactory Host(string connection = AyrportApiFactory.UnusedDatabase, bool enabled = true,
        bool redirect = true, string works = "games.ayrport.localhost")
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = connection,
            ["Storage:Mode"] = "local",
            ["Storage:Root"] = root.FullName,
            ["Processing:Mode"] = "disabled",
            ["WorkDelivery:Enabled"] = "true",
            ["WorkDelivery:RootDomain"] = works,
            ["WorkDelivery:Scheme"] = "http",
            ["WorkDelivery:Port"] = "5084",
            ["WorkDelivery:AppOrigin"] = "http://app.ayrport.localhost:4200"
        };
        if (enabled)
        {
            settings["WorkDelivery:SharedLibraries:0:Name"] = "Godot";
            settings["WorkDelivery:SharedLibraries:0:Kind"] = "wasm";
            settings["WorkDelivery:SharedLibraries:0:Sha256"] = Digest(Engine);
            settings["WorkDelivery:SharedLibraries:1:Name"] = "Scene library";
            settings["WorkDelivery:SharedLibraries:1:Kind"] = "javascript";
            settings["WorkDelivery:SharedLibraries:1:Sha256"] = Digest(Script);
        }
        if (!redirect) settings["WorkDelivery:RedirectSharedLibraries"] = "false";
        return new AyrportApiFactory(settings, configure: builder => builder.UseTestSubject("publisher"));
    }

    private static HttpClient Client(AyrportApiFactory host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    [Theory]
    [InlineData(true, "(response-origin \"http://shared.games.ayrport.localhost:5084/_shared/*\");redirects=allow")]
    [InlineData(false, "(response-origin)")]
    public async Task Every_answer_on_a_work_host_carries_the_policies_of_a_work_origin(bool libraries, string connections)
    {
        await using var host = Host(enabled: libraries);
        using var client = Client(host);
        async Task<string> PolicyAsync(string path, HttpStatusCode status, bool worker = false, string? label = null,
            string? cookie = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"http://{label ?? "g-l" + Guid.NewGuid().ToString("N")}.games.ayrport.localhost:5084{path}");
            if (worker) request.Headers.Add("Service-Worker", "script");
            if (cookie is not null) request.Headers.Add("Cookie", cookie);
            using var response = await client.SendAsync(request);
            Assert.Equal(status, response.StatusCode);
            Assert.Equal(connections, Assert.Single(response.Headers.GetValues("Connection-Allowlist")));
            return Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        }

        // No session, an address of the app, a service worker, a host without a launch, and a failure: no database here.
        const string refusal = "default-src 'none'; sandbox";
        Assert.Equal(refusal, await PolicyAsync("/index.html", HttpStatusCode.NotFound));
        Assert.Equal(refusal, await PolicyAsync("/api/config", HttpStatusCode.NotFound));
        Assert.Equal(refusal, await PolicyAsync("/robots.txt", HttpStatusCode.NotFound));
        Assert.Equal(refusal, await PolicyAsync("/index.html", HttpStatusCode.NotFound, worker: true));
        Assert.Equal(refusal, await PolicyAsync("/__ayr/any/open", HttpStatusCode.NotFound, label: "g-x"));
        Assert.Equal(refusal, await PolicyAsync("/index.html", HttpStatusCode.InternalServerError,
            cookie: "ayrport-work=" + new string('A', 43)));
        // A private test's host is a work host too.
        foreach (var label in new[] { null, "t-" + Guid.NewGuid().ToString("N") })
        {
            Assert.Contains("script-src 'sha256-", await PolicyAsync("/__ayr/any/open", HttpStatusCode.OK, label: label));
            // The one service worker there is Ayrport's. It reaches the start's own files and the engine files.
            Assert.Equal("default-src 'none'; connect-src 'self'" + (libraries ? $" {Origin}/_shared/" : ""),
                await PolicyAsync("/__ayr/any/worker.js", HttpStatusCode.OK, worker: true, label: label));
            Assert.Equal(refusal, await PolicyAsync("/__ayr/any/close", HttpStatusCode.OK, label: label));
            var origin = $"http://{label ?? "g-l" + Guid.NewGuid().ToString("N")}.games.ayrport.localhost:5084/__ayr/any/";
            using var worker = await client.GetAsync(origin + "worker.js");
            Assert.Equal("/", Assert.Single(worker.Headers.GetValues("Service-Worker-Allowed")));
            // Everything of this start, and no cookies, which are those of the whole domain.
            using var close = await client.GetAsync(origin + "close");
            Assert.Equal("\"storage\"", Assert.Single(close.Headers.GetValues("Clear-Site-Data")));
            Assert.Equal(refusal, await PolicyAsync("/index.html", HttpStatusCode.NotFound, label: label));
        }

        foreach (var path in new[] { "open", "worker.js", "close" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("http://app.ayrport.localhost:4200/__ayr/any/" + path)).StatusCode);

        // The app's own pages and API keep theirs.
        using var app = await client.GetAsync("http://app.ayrport.localhost:4200/api/config");
        Assert.False(app.Headers.Contains("Connection-Allowlist"));
    }

    /// <summary>Both ways are about the whole site. On the app's own site they would sign people out.</summary>
    [Theory]
    [InlineData("games.ayrport.localhost", false)]
    [InlineData("games.example.localhost", true)]
    public async Task A_start_begins_without_any_cookie_where_works_have_a_site_of_their_own(string works, bool own)
    {
        await using var host = Host(works: works);
        using var client = Client(host);
        using var open = await client.GetAsync($"http://g-l{Guid.NewGuid():N}.{works}:5084/__ayr/any/open");
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        Assert.Equal(own ? ["\"cookies\""] : [], open.Headers.TryGetValues("Clear-Site-Data", out var clears) ? clears : []);
        var clean = await client.GetStringAsync(host.Services.GetRequiredService<LaunchPages>().CleanAddress);
        Assert.Contains($"if ({(own ? "true" : "false")} && ", clean);
    }

    /// <summary>
    /// What comes before every start: a page that browsers keep, on a domain that has nothing else, and only in the app's frame.
    /// </summary>
    [Fact]
    public async Task The_page_before_a_start_is_the_same_for_all_and_has_another_address_when_it_changes()
    {
        await using var host = Host();
        await using var other = Host(enabled: false);
        using var client = Client(host);
        var address = host.Services.GetRequiredService<LaunchPages>().CleanAddress;
        Assert.Matches("^" + Origin.Replace("shared.", "start.") + "/__ayr/clean-[0-9a-f]{12}$", address);
        Assert.Equal(address, other.Services.GetRequiredService<LaunchPages>().CleanAddress);

        using var page = await client.GetAsync(address);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("public, max-age=31536000, immutable", page.Headers.CacheControl!.ToString());
        Assert.False(page.Headers.Contains("Set-Cookie"));
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("[\"games.ayrport.localhost\"]", html);
        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(html.Split("<script>")[1].Split("</script>")[0])));
        Assert.StartsWith($"default-src 'none'; script-src 'sha256-{hash}'; frame-ancestors http://app.ayrport.localhost:4200; ",
            Assert.Single(page.Headers.GetValues("Content-Security-Policy")));
        foreach (var wrong in new[] { address[..^1] + "x", address.Replace("start.", $"g-l{Guid.NewGuid():N}."),
                     address.Replace("start.", "shared."), address.Replace("start.games", "app") })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(wrong)).StatusCode);
    }

    [Fact]
    public async Task Object_storage_shares_the_verified_engine_after_one_fill_even_with_concurrent_first_launches()
    {
        var bucket = new InMemoryStorage();
        await using var services = new ServiceCollection().AddSingleton<IProcessingStorage>(bucket).BuildServiceProvider();
        SharedLibraryStore Replica() => new(Options.Create(new StorageOptions { Mode = StorageMode.Gcs }),
            services, NullLogger<SharedLibraryStore>.Instance);
        using var first = Replica();
        using var second = Replica();
        var file = new WorkFileGrant(Guid.NewGuid(), "engine.wasm", new(Engine.Length, Digest(Engine), "application/wasm"),
            "ws_test", null, null);
        var source = GcsWorkStorage.ReleaseKey(file.ReleaseId, file.Path);
        var key = $"shared/sha256/{file.File.Sha256}";
        bucket.Files[source] = Engine;

        Assert.Null((await second.OpenAsync(file.File.Sha256, true, default)).Content);
        Assert.False(await first.EnsureAsync(file with { File = file.File with { Bytes = SharedLibraryStore.MaxBytes + 1L } }, default));
        var fills = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => first.EnsureAsync(file, default)));
        Assert.All(fills, ok => Assert.True(ok));
        Assert.Equal(1, bucket.EngineWrites);
        Assert.Equal(Engine, bucket.Files[key]);

        // Neither a previous miss nor a broken compressed copy may change the bytes.
        bucket.Files.TryRemove(source, out _);
        bucket.Files[key + ".br"] = "broken"u8.ToArray();
        var (content, encoded) = await second.OpenAsync(file.File.Sha256, true, default);
        Assert.True(encoded);
        await using var decoded = new BrotliStream(content!, CompressionMode.Decompress);
        Assert.Equal(file.File.Sha256, Convert.ToHexStringLower(await SHA256.HashDataAsync(decoded)));
    }

    private sealed class InMemoryStorage : IProcessingStorage
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Files = new();
        public int EngineWrites;
        public string ReleaseBucket => "releases";
        public string UploadBucket => "uploads";
        public async Task DownloadAsync(string bucket, string key, Stream destination, CancellationToken ct,
            long? start = null, long? end = null)
        {
            Assert.Equal(ReleaseBucket, bucket);
            if (!Files.TryGetValue(key, out var bytes)) throw new FileNotFoundException();
            await destination.WriteAsync(bytes, ct);
        }
        public async Task UploadAsync(string bucket, string key, Stream content, string contentType, CancellationToken ct)
        {
            Assert.Equal(ReleaseBucket, bucket);
            using var bytes = new MemoryStream();
            await content.CopyToAsync(bytes, ct);
            Files[key] = bytes.ToArray();
            if (!key.EndsWith(".br", StringComparison.Ordinal)) Interlocked.Increment(ref EngineWrites);
        }
        public Task CopyAsync(string bucket, string from, string to, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> SignReadAsync(string bucket, string key, TimeSpan ttl, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<string> SignWriteAsync(string bucket, string key, TimeSpan ttl, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task DeleteAsync(string bucket, string key, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteReleaseAsync(Guid releaseId, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_second_replica_serves_verified_bytes_without_the_source_release_or_any_player_credentials()
    {
        var file = new WorkFileGrant(Guid.NewGuid(), "index.wasm", new(Engine.Length, Digest(Engine), "application/wasm"),
            "ws_test", null, null);
        var release = Directory.CreateDirectory(Path.Combine(root.FullName, "releases", file.ReleaseId.ToString("N")));
        var path = Path.Combine(release.FullName, file.Path);
        await using (var writer = Host())
        {
            var store = writer.Services.GetRequiredService<SharedLibraryStore>();
            // A file changed after inventory verification cannot populate a public URL.
            await File.WriteAllBytesAsync(path, new byte[Engine.Length]);
            Assert.False(await store.EnsureAsync(file, CancellationToken.None));
            using var client = Client(writer);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(EngineUrl)).StatusCode);
            await File.WriteAllBytesAsync(path, Engine);
            Assert.True(await store.EnsureAsync(file, CancellationToken.None));
        }
        release.Delete(recursive: true);
        // A staged replica must still handle a redirect issued by an enabled replica.
        await using var reader = Host(redirect: false);
        using var browser = Client(reader);
        var response = await browser.GetAsync(EngineUrl);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Engine, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/wasm", response.Content.Headers.ContentType!.MediaType);
        Assert.True(response.Headers.CacheControl?.Public);
        Assert.Contains("immutable", response.Headers.CacheControl!.ToString());
        Assert.Equal(TimeSpan.FromDays(365), response.Headers.CacheControl.MaxAge);
        Assert.Contains("Accept-Encoding", response.Headers.Vary);
        Assert.Equal(["*"], response.Headers.GetValues("Access-Control-Allow-Origin"));
        Assert.Equal(["cross-origin"], response.Headers.GetValues("Cross-Origin-Resource-Policy"));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
        Assert.False(response.Headers.Contains("Set-Cookie"));

        var request = new HttpRequestMessage(HttpMethod.Get, EngineUrl);
        request.Headers.AcceptEncoding.ParseAdd("br");
        var compressed = await browser.SendAsync(request);
        Assert.Equal(["br"], compressed.Content.Headers.ContentEncoding);
        using var bytes = new MemoryStream();
        await using var decode = new BrotliStream(await compressed.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        await decode.CopyToAsync(bytes);
        Assert.Equal(Engine, bytes.ToArray());
        var head = await browser.SendAsync(new HttpRequestMessage(HttpMethod.Head, EngineUrl));
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(Engine.Length, head.Content.Headers.ContentLength);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());

        foreach (var url in new[] { EngineUrl + "?alias=1", EngineUrl.Replace(".wasm", ".js"),
                     EngineUrl.Replace("shared.games", "other.games"), $"{Origin}/api/config", $"{Origin}/__ayr/any/open" })
            Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync(url)).StatusCode);
        var worker = new HttpRequestMessage(HttpMethod.Get, EngineUrl);
        worker.Headers.Add("Service-Worker", "script");
        Assert.Equal(HttpStatusCode.NotFound, (await browser.SendAsync(worker)).StatusCode);
        await using var unpinned = Host(enabled: false);
        using var disabled = Client(unpinned);
        Assert.Equal(HttpStatusCode.NotFound, (await disabled.GetAsync(EngineUrl)).StatusCode);

        // A new instance must verify the durable copy before publishing it, too.
        await File.WriteAllBytesAsync(Path.Combine(root.FullName, "shared", "sha256", file.File.Sha256),
            new byte[Engine.Length]);
        await using var fresh = Host();
        using var clean = Client(fresh);
        Assert.Equal(HttpStatusCode.NotFound, (await clean.GetAsync(EngineUrl)).StatusCode);
    }

    [PostgresFact]
    public async Task Launch_access_is_rechecked_and_only_matching_whole_script_or_engine_requests_redirect()
    {
        var connection = PostgresFactAttribute.ServerConnectionString;
        await using var database = await TemporaryDatabase.CreateAsync(connection);
        await using var host = Host(database.ConnectionString);
        using var client = Client(host);
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        await db.Database.MigrateAsync();
        var workspace = await PlayableWorks.PersonalAsync(client);
        host.Accounts!.Publish(workspace);
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
        var release = await db.WorkReleases.Where(r => r.WorkId == work).Select(r => r.Id).SingleAsync();
        var dir = Directory.CreateDirectory(Path.Combine(root.FullName, "releases", release.ToString("N")));
        const string javascript = "text/javascript";
        foreach (var (path, type, data) in new[] { ("engine.wasm", "application/wasm", Engine), ("scene.mjs", javascript, Script),
                     ("main.js", javascript, "main()"u8.ToArray()), ("misnamed.js", javascript, Engine) })
        {
            await File.WriteAllBytesAsync(Path.Combine(dir.FullName, path), data);
            db.ReleaseFiles.Add(TestVersions.File(release, path, type, data.Length, Digest(data)));
        }
        await db.SaveChangesAsync();

        var launch = await LaunchedWork.StartAsync(client, work);
        // The size of a start leaves out the engine files, which each visitor gets once.
        Assert.Equal("main()".Length + 10, launch.Bytes);
        var cookie = await launch.OpenAsync(client);
        Uri Address(string path) => new($"{launch.Origin}/{path}");
        Task<HttpResponseMessage> Request(string path, string dest = "empty", HttpMethod? method = null,
            bool range = false, string mode = "cors")
        {
            var message = new HttpRequestMessage(method ?? HttpMethod.Get, Address(path));
            message.Headers.Add("Cookie", cookie);
            message.Headers.Add("Sec-Fetch-Dest", dest);
            message.Headers.Add("Sec-Fetch-Mode", mode);
            if (range) message.Headers.Range = new(0, 3);
            return client.SendAsync(message);
        }

        var engine = await Request("engine.wasm");
        Assert.Equal(HttpStatusCode.Found, engine.StatusCode);
        Assert.True(engine.Headers.CacheControl?.NoStore);
        Assert.Equal(EngineUrl, engine.Headers.Location!.AbsoluteUri);
        // A browser follows no redirect to another address with a header of ours, so Ayrport's worker gets to know where it is.
        using (var asked = new HttpRequestMessage(HttpMethod.Get, Address("engine.wasm")))
        {
            asked.Headers.Add("Ayrport-Session", cookie.Split('=')[1]);
            asked.Headers.Add("Sec-Fetch-Mode", "cors");
            var told = await client.SendAsync(asked);
            Assert.Equal((HttpStatusCode.NoContent, EngineUrl), (told.StatusCode, Assert.Single(told.Headers.GetValues("Ayrport-At"))));
        }

        // A broken public copy must not break the original, metered work download.
        var badCopy = Path.Combine(root.FullName, "shared", "sha256", Digest(Script));
        await File.WriteAllBytesAsync(badCopy, new byte[Script.Length]);
        var fallback = await Request("scene.mjs", "script");
        Assert.Equal(HttpStatusCode.OK, fallback.StatusCode);
        Assert.True(fallback.Headers.CacheControl?.NoStore);
        Assert.Equal(Script, await fallback.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ScriptUrl)).StatusCode);
        File.Delete(badCopy);

        var script = await Request("scene.mjs", "script");
        Assert.Equal(HttpStatusCode.Found, script.StatusCode);
        Assert.Equal(ScriptUrl, script.Headers.Location!.AbsoluteUri);
        var shared = await client.GetAsync(ScriptUrl);
        Assert.Equal("application/javascript", shared.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Script, await shared.Content.ReadAsByteArrayAsync());
        Assert.Equal(Script.Length, await host.Services.SentAsync(db, workspace));
        await using var staged = Host(database.ConnectionString, redirect: false);
        staged.Accounts = host.Accounts;
        using var stagedClient = Client(staged);
        var privateRequest = new HttpRequestMessage(HttpMethod.Get, Address("engine.wasm"));
        privateRequest.Headers.Add("Cookie", cookie);
        var direct = await stagedClient.SendAsync(privateRequest);
        Assert.Equal(HttpStatusCode.OK, direct.StatusCode);
        Assert.True(direct.Headers.CacheControl?.NoStore);
        Assert.Equal(Engine, await direct.Content.ReadAsByteArrayAsync());

        var main = await Request("main.js", "script");
        Assert.Equal("main()", await main.Content.ReadAsStringAsync());
        Assert.True(main.Headers.CacheControl?.NoStore);
        var policy = main.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains($"connect-src 'self' blob: data: {Origin}/_shared/; ", policy);
        Assert.Contains($"{Origin}/_shared/*", main.Headers.GetValues("Connection-Allowlist").Single());
        Assert.Equal(HttpStatusCode.OK, (await Request("misnamed.js", "script")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Request("scene.mjs", "worker")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Request("engine.wasm", mode: "same-origin")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Request("engine.wasm", method: HttpMethod.Head)).StatusCode);
        var partial = await Request("engine.wasm", range: true);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal(Engine[..4], await partial.Content.ReadAsByteArrayAsync());

        // A public copy never authorizes the original work URL.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Address("engine.wasm"))).StatusCode);
        await db.Works.Where(g => g.Id == work).ExecuteUpdateAsync(set => set.SetProperty(g => g.IsPublished, false));
        Assert.Equal(HttpStatusCode.NotFound, (await Request("engine.wasm")).StatusCode);
    }
}
