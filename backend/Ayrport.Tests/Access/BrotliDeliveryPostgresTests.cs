using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Access;

/// <summary>
/// A release file's Brotli copy (<see cref="ReleaseEncodings"/>) on a launch's own origin: sent whole to a browser that
/// accepts <c>br</c>, counted at its own size, and never for a range, a browser that doesn't accept it, or a copy
/// that local storage has lost. The same session then keeps its release after the publisher activates another one,
/// is renewed in its last hour, and ends when its release is deleted.
/// </summary>
public sealed class BrotliDeliveryPostgresTests
{
    [PostgresFact]
    public async Task The_copy_is_sent_to_browsers_that_accept_it_and_counts_what_was_sent()
    {
        var connection = PostgresFactAttribute.ServerConnectionString;
        await using (var migration = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(connection).Options))
            await migration.Database.MigrateAsync();

        var scratch = Path.Combine(Path.GetTempPath(), "ayrport-brotli-test-" + Guid.NewGuid().ToString("N"));
        var workId = Guid.NewGuid();
        var releaseId = Guid.NewGuid();
        var accounts = new TestAccounts();
        var workspaceId = accounts.Personal("creator");
        accounts.Publish(workspaceId);
        var script = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 3000)
            .Select(i => $"export const level{i} = {{ width: {i % 40}, height: 12 }};\n")));
        var lost = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("lost copy ", 500)));
        var releaseDir = Path.Combine(scratch, "releases", releaseId.ToString("N"));
        Directory.CreateDirectory(releaseDir);
        await File.WriteAllBytesAsync(Path.Combine(releaseDir, "game.js"), script);
        await File.WriteAllBytesAsync(Path.Combine(releaseDir, "lost.js"), lost);
        var encodedDir = Path.Combine(scratch, "encoded", releaseId.ToString("N"), "br");
        Directory.CreateDirectory(encodedDir);
        byte[] compressed;
        using (var buffer = new MemoryStream())
        {
            await ReleaseEncodings.CompressAsync(new MemoryStream(script), buffer, ReleaseEncodings.BestQuality,
                CancellationToken.None);
            compressed = buffer.ToArray();
        }
        await File.WriteAllBytesAsync(Path.Combine(encodedDir, "game.js"), compressed);

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseTestAccounts(accounts);
            builder.UseTestSubject("player-1");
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
                    ["WorkDelivery:Port"] = "80",
                    ["WorkDelivery:AppOrigin"] = "http://localhost"
                }));
            builder.ConfigureServices(services => services.AddSingleton<StoragePaths>());
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false
        });
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var now = DateTimeOffset.UtcNow;
        await db.KnowAsync(workspaceId);
        db.Works.Add(new WorkRecord
        {
            Id = workId, WorkspaceId = workspaceId, Slug = "brotli-" + workId.ToString("N"),
            Title = "Brotli delivery test", Description = "Test", Audience = WorkAudience.Public,
            IsPublished = true, ActiveReleaseId = releaseId, MetadataRevision = 1, CreatedAt = now, UpdatedAt = now
        });
        var archiveSha = new string('a', 64);
        db.WorkReleases.Add(new WorkReleaseRecord
        {
            ArtifactJson = Ayrport.Application.Works.ArtifactOutput.DefaultManifest,
            Id = releaseId, WorkId = workId, Sha256 = archiveSha, StorageKey = "releases/" + releaseId.ToString("N"),
            IsValidated = true, CreatedAt = now, ValidatedAt = now
        });
        var scriptSha = Convert.ToHexStringLower(SHA256.HashData(script));
        db.ReleaseFiles.AddRange(
            new ReleaseFileRecord
            {
                ReleaseId = releaseId, Path = "game.js", Bytes = script.Length, Sha256 = scriptSha,
                BrotliBytes = compressed.Length
            },
            // Its row says it has a copy, but local storage lost it: the file is served as stored.
            new ReleaseFileRecord
            {
                ReleaseId = releaseId, Path = "lost.js", Bytes = lost.Length,
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(lost)), BrotliBytes = 40
            });
        await db.SaveChangesAsync();

        try
        {
            var launch = await client.PostAsync($"/api/works/{workId}/launch", null);
            Assert.Equal(HttpStatusCode.OK, launch.StatusCode);
            using var launchBody = JsonDocument.Parse(await launch.Content.ReadAsStringAsync());
            var embed = launchBody.RootElement.GetProperty("embedUrl").GetString()!;
            var host = new Uri(embed).Host;
            var redeem = new HttpRequestMessage(HttpMethod.Post, "/__session")
            {
                Content = JsonContent.Create(new { ticket = embed.Split("#ticket=", 2)[1] })
            };
            redeem.Headers.Host = host;
            var session = await client.SendAsync(redeem);
            Assert.Equal(HttpStatusCode.NoContent, session.StatusCode);
            var cookie = session.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
            long expectedUsage = 0;
            Task<long> SentAsync() => factory.Services.SentAsync(db, workspaceId);

            // A browser that accepts br gets the copy, counted at its own size.
            var encoded = await SendAsync(client, HttpMethod.Get, host, "/game.js", cookie, "gzip, deflate, br");
            Assert.Equal(HttpStatusCode.OK, encoded.StatusCode);
            Assert.Equal(["br"], encoded.Content.Headers.ContentEncoding);
            Assert.Equal("text/javascript", encoded.Content.Headers.ContentType!.MediaType);
            Assert.Equal(compressed.Length, encoded.Content.Headers.ContentLength);
            Assert.Equal($"\"{scriptSha}-br\"", encoded.Headers.ETag!.Tag);
            Assert.Contains("Accept-Encoding", encoded.Headers.Vary);
            Assert.Contains("frame-ancestors http://localhost",
                encoded.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Equal("?1", encoded.Headers.GetValues("Origin-Agent-Cluster").Single());
            var body = await encoded.Content.ReadAsByteArrayAsync();
            Assert.Equal(compressed, body);
            await using (var brotli = new BrotliStream(new MemoryStream(body), CompressionMode.Decompress))
            using (var decoded = new MemoryStream())
            {
                await brotli.CopyToAsync(decoded);
                Assert.Equal(script, decoded.ToArray());
            }
            expectedUsage += compressed.Length;
            Assert.Equal(expectedUsage, await SentAsync());

            // HEAD describes the same representation and counts nothing.
            var head = await SendAsync(client, HttpMethod.Head, host, "/game.js", cookie, "br");
            Assert.Equal(HttpStatusCode.OK, head.StatusCode);
            Assert.Equal(["br"], head.Content.Headers.ContentEncoding);
            Assert.Equal(compressed.Length, head.Content.Headers.ContentLength);
            Assert.Equal(expectedUsage, await SentAsync());

            // Without br, or with a range, the file is sent as stored, and still varies by Accept-Encoding.
            var plain = await SendAsync(client, HttpMethod.Get, host, "/game.js", cookie, "gzip, br;q=0");
            Assert.Equal(HttpStatusCode.OK, plain.StatusCode);
            Assert.Empty(plain.Content.Headers.ContentEncoding);
            Assert.Equal($"\"{scriptSha}\"", plain.Headers.ETag!.Tag);
            Assert.Contains("Accept-Encoding", plain.Headers.Vary);
            Assert.Equal(script, await plain.Content.ReadAsByteArrayAsync());
            expectedUsage += script.Length;
            Assert.Equal(expectedUsage, await SentAsync());

            var range = await SendAsync(client, HttpMethod.Get, host, "/game.js", cookie, "br", "bytes=0-6");
            Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
            Assert.Empty(range.Content.Headers.ContentEncoding);
            Assert.Equal(script[..7], await range.Content.ReadAsByteArrayAsync());
            expectedUsage += 7;
            Assert.Equal(expectedUsage, await SentAsync());

            var fallback = await SendAsync(client, HttpMethod.Get, host, "/lost.js", cookie, "br");
            Assert.Equal(HttpStatusCode.OK, fallback.StatusCode);
            Assert.Empty(fallback.Content.Headers.ContentEncoding);
            Assert.Equal(lost, await fallback.Content.ReadAsByteArrayAsync());
            expectedUsage += lost.Length;
            Assert.Equal(expectedUsage, await SentAsync());

            // The publisher activates another validated release: the work in progress keeps loading its own.
            var nextId = Guid.NewGuid();
            db.WorkReleases.Add(new WorkReleaseRecord
            {
                ArtifactJson = Ayrport.Application.Works.ArtifactOutput.DefaultManifest,
                Id = nextId, WorkId = workId, Sha256 = new string('b', 64),
                StorageKey = "releases/" + nextId.ToString("N"), IsValidated = true, CreatedAt = now, ValidatedAt = now
            });
            await db.SaveChangesAsync();
            await db.Works.Where(g => g.Id == workId)
                .ExecuteUpdateAsync(set => set.SetProperty(g => g.ActiveReleaseId, nextId));
            var kept = await SendAsync(client, HttpMethod.Get, host, "/lost.js", cookie, "identity");
            Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
            Assert.False(kept.Headers.Contains("Set-Cookie"));

            // In its last hour, a file request renews the session: the same token, two more hours.
            var launchId = Guid.Parse(host.Split('.')[0]["g-l".Length..]);
            await db.WorkLaunches.Where(l => l.Id == launchId)
                .ExecuteUpdateAsync(set => set.SetProperty(l => l.SessionExpiresAt, DateTimeOffset.UtcNow.AddMinutes(30)));
            var renewed = await SendAsync(client, HttpMethod.Get, host, "/lost.js", cookie, "identity");
            Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
            var renewedCookie = renewed.Headers.GetValues("Set-Cookie").Single();
            Assert.StartsWith(cookie + ";", renewedCookie);
            Assert.Contains("httponly", renewedCookie, StringComparison.OrdinalIgnoreCase);
            var expires = await db.WorkLaunches.AsNoTracking().Where(l => l.Id == launchId)
                .Select(l => l.SessionExpiresAt).SingleAsync();
            Assert.InRange(expires!.Value, DateTimeOffset.UtcNow.AddMinutes(110), DateTimeOffset.UtcNow.AddMinutes(121));

            // Deleting the launched release ends the session's files.
            await db.WorkReleases.Where(r => r.Id == releaseId)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsValidated, false));
            var gone = await SendAsync(client, HttpMethod.Get, host, "/lost.js", cookie, "identity");
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Works.Where(g => g.Id == workId).ExecuteDeleteAsync();
            await db.Downloads.Where(u => u.WorkspaceId == workspaceId).ExecuteDeleteAsync();
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string host,
        string path, string cookie, string acceptEncoding, string? range = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Host = host;
        request.Headers.TryAddWithoutValidation("Cookie", cookie);
        request.Headers.TryAddWithoutValidation("Accept-Encoding", acceptEncoding);
        if (range is not null) request.Headers.TryAddWithoutValidation("Range", range);
        return client.SendAsync(request);
    }

    private static async Task<long> UsageAsync(AyrportDbContext db, string workspaceId) =>
        await db.Downloads.AsNoTracking().Where(u => u.WorkspaceId == workspaceId)
            .Select(u => u.Bytes).SingleOrDefaultAsync();
}
