using System.IO.Compression;
using System.Net;
using System.Text;
using Ayrport.Api.Storage;
using Ayrport.Domain.Access;
using Ayrport.Tests.Format;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Tests.Access;

/// <summary>
/// What a work's own address answers: its files with their types and rules, exactly the bytes that were counted, and nothing else.
/// </summary>
public sealed class WorkFileDeliveryPostgresTests
{
    private const string App = "https://app.example.test";

    [PostgresFact]
    public async Task A_file_is_sent_with_the_type_of_the_contents_list_and_the_rules_of_a_work()
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var work = await hosts.SeedAsync(db, hosts.Publisher(),
        [
            ("index.html", "text/html", "<p>page"), ("a b/é.json", "application/json", "{}"), ("page.txt", "text/html", "<p>text"),
            // A name that is an address of the app, on the app's own host only.
            ("api/config", "application/json", "{}"),
            ("art.svg", "image/svg+xml", "<svg/>"),
            ("print.pdf", "application/pdf", "%PDF"), ("song.bin", "audio/mpeg", "song"), ("__ayr/work.ayr", "application/zip", "packed"),
            ("__ayr/source.ayr", "application/zip", "source")
        ]);
        var release = await db.WorkReleases.Select(r => r.Id).SingleAsync();
        // The packed files lie beside a version's files, but no list has them.
        await db.ReleaseFiles.Where(f => f.Path.StartsWith("__ayr/")).ExecuteDeleteAsync();
        Assert.True(File.Exists(Path.Combine(hosts.Root, "releases", release.ToString("N"), "__ayr", "work.ayr")));
        var frame = hosts.People.Anonymous();
        var launch = await LaunchedWork.StartAsync(frame, work);
        var cookie = await launch.OpenAsync(frame);

        foreach (var (path, type) in new[]
        {
            ("index.html", "text/html; charset=utf-8"), ("a%20b/%C3%A9.json", "application/json; charset=utf-8"),
            ("api/config", "application/json; charset=utf-8"),
            ("page.txt", "text/html; charset=utf-8"),
            ("art.svg", "image/svg+xml; charset=utf-8"), ("print.pdf", "application/octet-stream"), ("song.bin", "audio/mpeg")
        })
        {
            using var file = await launch.SendAsync(frame, path, cookie);
            Assert.Equal(HttpStatusCode.OK, file.StatusCode);
            Assert.Equal(type, file.Content.Headers.ContentType!.ToString());
            AssertRules(file);
            var policy = Header(file, "Content-Security-Policy");
            foreach (var rule in new[]
            {
                "default-src 'none'", "script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval' blob:", "connect-src 'self' blob: data:",
                "worker-src 'self'", "frame-src blob:;",
                "object-src 'none'", "form-action 'none'", $"frame-ancestors 'self' {App}",
                "sandbox allow-scripts allow-same-origin allow-forms allow-pointer-lock"
            })
                Assert.Contains(rule, policy);
            Assert.DoesNotContain("allow-top-navigation", policy);
            Assert.DoesNotContain("allow-popups", policy);
        }

        // Exact names only, and nothing that isn't a file of the work, whoever asks.
        foreach (var path in new[]
        {
            "", "INDEX.html", "a b", "ayr.json", "mimetype", "source/index.html", "META-INF/signatures.json",
            "__ayr/work.ayr", "__ayr/source.ayr",
            "__ayr/", "api/works", "mcp", "health", "robots.txt"
        })
        {
            using var refused = await launch.SendAsync(frame, path, cookie);
            Assert.True(refused.StatusCode == HttpStatusCode.NotFound, path);
            AssertRules(refused);
            Assert.Equal("default-src 'none'; sandbox", Header(refused, "Content-Security-Policy"));
        }
        foreach (var header in new[]
        {
            ("Service-Worker", "script"), ("Sec-Fetch-Dest", "document"), ("Sec-Fetch-Dest", "sharedworker"),
            ("Sec-Fetch-Dest", "serviceworker")
        })
        {
            using var refused = await launch.SendAsync(frame, "index.html", cookie, headers: header);
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            AssertRules(refused);
        }
        using var written = await launch.SendAsync(frame, "api/config", cookie, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.NotFound, written.StatusCode);
        AssertRules(written);
    }

    private static string Header(HttpResponseMessage response, string name) => Assert.Single(response.Headers.GetValues(name));

    private static void AssertRules(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal(("nosniff", "no-referrer", "?1", "same-origin", "off", "(response-origin)"),
            (Header(response, "X-Content-Type-Options"), Header(response, "Referrer-Policy"), Header(response, "Origin-Agent-Cluster"),
                Header(response, "Cross-Origin-Resource-Policy"), Header(response, "X-DNS-Prefetch-Control"),
                Header(response, "Connection-Allowlist")));
        Assert.Contains("camera=()", Header(response, "Permissions-Policy"));
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    /// <summary>
    /// A file's Brotli copy (<see cref="ReleaseEncodings"/>) goes whole to a browser that accepts <c>br</c>, and never for a range or when
    /// local storage has lost it. The session keeps its version after the publisher activates another one, is renewed in its last hour, and
    /// ends when its version is deleted.
    /// </summary>
    [PostgresFact]
    public async Task What_is_sent_is_what_counts_as_a_copy_as_a_range_or_whole()
    {
        await using var hosts = await WorkHosts.CreateAsync();
        await using var db = hosts.Db();
        var workspace = hosts.Publisher();
        var script = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 3000)
            .Select(i => $"export const level{i} = {{ width: {i % 40}, height: 12 }};\n")));
        var lost = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("lost copy ", 500)));
        var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
        var release = await db.WorkReleases.Select(r => r.Id).SingleAsync();
        await hosts.StoreAsync(db, release, ("game.js", "text/javascript", script), ("lost.js", "text/javascript", lost));
        using var copy = new MemoryStream();
        await ReleaseEncodings.CompressAsync(new MemoryStream(script), copy, ReleaseEncodings.BestQuality, CancellationToken.None);
        var compressed = copy.ToArray();
        var encodedDir = Directory.CreateDirectory(Path.Combine(hosts.Root, "encoded", release.ToString("N"), "br"));
        await File.WriteAllBytesAsync(Path.Combine(encodedDir.FullName, "game.js"), compressed);
        // The record of the other says that it has a copy too, but local storage lost it.
        await db.ReleaseFiles.Where(f => f.Path.EndsWith(".js"))
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.BrotliBytes, f => f.Path == "game.js" ? compressed.Length : 40));

        var host = hosts.People.Host("player");
        var client = host.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
        var launch = await LaunchedWork.StartAsync(client, work);
        var cookie = await launch.OpenAsync(client);
        long sent = 0;
        async Task<HttpResponseMessage> SendAsync(string path, string accepts, int counted, string? range = null, HttpMethod? method = null)
        {
            var response = await launch.SendAsync(client, path, cookie, method,
                [("Accept-Encoding", accepts), .. range is null ? [] : new[] { ("Range", range) }]);
            await response.Content.LoadIntoBufferAsync();
            sent += counted;
            Assert.Equal(sent, await host.Services.SentAsync(db, workspace));
            Assert.Contains("Accept-Encoding", response.Headers.Vary);
            return response;
        }

        var encoded = await SendAsync("game.js", "gzip, deflate, br", compressed.Length);
        Assert.Equal(HttpStatusCode.OK, encoded.StatusCode);
        Assert.Equal(["br"], encoded.Content.Headers.ContentEncoding);
        Assert.Equal("text/javascript", encoded.Content.Headers.ContentType!.MediaType);
        Assert.Equal(compressed.Length, encoded.Content.Headers.ContentLength);
        Assert.Equal($"\"{AyrBuilder.Sha256(script)}-br\"", encoded.Headers.ETag!.Tag);
        AssertRules(encoded);
        Assert.Contains($"frame-ancestors 'self' {App}", Header(encoded, "Content-Security-Policy"));
        await using (var brotli = new BrotliStream(await encoded.Content.ReadAsStreamAsync(), CompressionMode.Decompress))
        using (var decoded = new MemoryStream())
        {
            await brotli.CopyToAsync(decoded);
            Assert.Equal(script, decoded.ToArray());
        }

        // HEAD describes the same and counts nothing.
        var head = await SendAsync("game.js", "br", 0, method: HttpMethod.Head);
        Assert.Equal(HttpStatusCode.OK, head.StatusCode);
        Assert.Equal(["br"], head.Content.Headers.ContentEncoding);
        Assert.Equal(compressed.Length, head.Content.Headers.ContentLength);

        // Without br, or for a range, the file goes as it is stored.
        var plain = await SendAsync("game.js", "gzip, br;q=0", script.Length);
        Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
        Assert.Empty(plain.Content.Headers.ContentEncoding);
        Assert.Equal($"\"{AyrBuilder.Sha256(script)}\"", plain.Headers.ETag!.Tag);
        Assert.Equal(["bytes"], plain.Headers.AcceptRanges);
        Assert.Equal(script, await plain.Content.ReadAsByteArrayAsync());
        foreach (var (range, from, bytes) in new[]
        {
            ("bytes=0-6", 0, 7), ("bytes=100-", 100, script.Length - 100), ("bytes=-5", script.Length - 5, 5)
        })
        {
            var part = await SendAsync("game.js", "br", bytes, range);
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
            Assert.Empty(part.Content.Headers.ContentEncoding);
            Assert.Equal(($"bytes {from}-{from + bytes - 1}/{script.Length}", (long)bytes),
                (part.Content.Headers.ContentRange!.ToString(), part.Content.Headers.ContentLength));
            Assert.Equal(script[from..(from + bytes)], await part.Content.ReadAsByteArrayAsync());
        }
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable,
            (await SendAsync("game.js", "br", 0, $"bytes={script.Length}-")).StatusCode);

        var fallback = await SendAsync("lost.js", "br", lost.Length);
        Assert.Equal(HttpStatusCode.OK, fallback.StatusCode);
        Assert.Empty(fallback.Content.Headers.ContentEncoding);
        Assert.Equal(lost, await fallback.Content.ReadAsByteArrayAsync());

        // The publisher activates another version: the work that somebody plays keeps loading its own.
        var next = TestVersions.Release(work, TestVersions.Says(version: "2.0.0"));
        db.WorkReleases.Add(next);
        await db.SaveChangesAsync();
        await db.Works.ExecuteUpdateAsync(set => set.SetProperty(w => w.ActiveReleaseId, next.Id));
        var kept = await SendAsync("lost.js", "identity", lost.Length);
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.False(kept.Headers.Contains("Set-Cookie"));

        // In its last hour, a file request renews the session: the same token, two more hours.
        var row = db.WorkLaunches.Where(l => l.Id == launch.LaunchId);
        await row.ExecuteUpdateAsync(set => set.SetProperty(l => l.SessionExpiresAt, DateTimeOffset.UtcNow.AddMinutes(30)));
        var renewed = Header(await SendAsync("lost.js", "identity", lost.Length), "Set-Cookie");
        Assert.StartsWith(cookie + ";", renewed);
        Assert.Contains("httponly", renewed, StringComparison.OrdinalIgnoreCase);
        Assert.InRange((await row.Select(l => l.SessionExpiresAt).SingleAsync())!.Value, DateTimeOffset.UtcNow.AddMinutes(110),
            DateTimeOffset.UtcNow.AddMinutes(121));

        await db.WorkReleases.Where(r => r.Id == release).ExecuteUpdateAsync(set => set.SetProperty(r => r.IsValidated, false));
        Assert.Equal(HttpStatusCode.NotFound, await launch.StatusAsync(client, "lost.js", cookie));
    }
}
