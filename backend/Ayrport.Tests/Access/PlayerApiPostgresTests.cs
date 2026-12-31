using System.Net;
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

public sealed class PlayerApiPostgresTests
{
    [PostgresFact]
    public async Task Launch_is_one_use_and_game_host_and_saves_recheck_live_access()
    {
        var connection = PostgresFactAttribute.ServerConnectionString;
        await using (var migration = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(connection).Options))
            await migration.Database.MigrateAsync();

        var scratch = Path.Combine(Path.GetTempPath(), "ayrport-player-test-" + Guid.NewGuid().ToString("N"));
        var gameId = Guid.NewGuid();
        var releaseId = Guid.NewGuid();
        var accounts = new TestAccounts();
        var workspaceId = accounts.Personal("creator");
        accounts.Publish(workspaceId);
        var file = "<html><body>isolated game</body></html>";
        var releaseDir = Path.Combine(scratch, "releases", releaseId.ToString("N"));
        Directory.CreateDirectory(releaseDir);
        await File.WriteAllTextAsync(Path.Combine(releaseDir, "index.html"), file);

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
                    ["GameDelivery:RootDomain"] = "games.localhost",
                    ["GameDelivery:Enabled"] = "true",
                    ["GameDelivery:Scheme"] = "http",
                    ["GameDelivery:Port"] = "80",
                    ["GameDelivery:AppOrigin"] = "http://localhost"
                }));
            builder.ConfigureServices(services => services.AddSingleton<Ayrport.Api.Storage.StoragePaths>());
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
        await db.KnowAsync(workspaceId);
        db.Games.Add(new GameRecord
        {
            Id = gameId, WorkspaceId = workspaceId,
            Slug = "player-" + gameId.ToString("N"),
            Title = "Player API test", Description = "Test",
            Audience = GameAudience.Public, IsPublished = true,
            ActiveReleaseId = releaseId, MetadataRevision = 1,
            CreatedAt = now, UpdatedAt = now
        });
        var archiveSha = new string('a', 64);
        db.GameReleases.Add(new GameReleaseRecord
        {
            Id = releaseId, GameId = gameId, Sha256 = archiveSha,
            StorageKey = "releases/" + releaseId.ToString("N"),
            ArtifactJson = Ayrport.Application.Works.ArtifactOutput.DefaultManifest,
            IsValidated = true, CreatedAt = now, ValidatedAt = now
        });
        db.ReleaseFiles.Add(new ReleaseFileRecord
        {
            ReleaseId = releaseId, Path = "index.html",
            Bytes = Encoding.UTF8.GetByteCount(file),
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(file)))
        });
        await db.SaveChangesAsync();

        try
        {
            var legacyHost = $"g-{gameId:N}.games.localhost";
            var noCookie = await GameGetAsync(client, legacyHost, "/index.html");
            Assert.Equal(HttpStatusCode.NotFound, noCookie.StatusCode);

            var launch = await client.PostAsync($"/api/games/{gameId}/launch", null);
            Assert.True(launch.StatusCode == HttpStatusCode.OK,
                await launch.Content.ReadAsStringAsync());
            using var launchBody = JsonDocument.Parse(await launch.Content.ReadAsStringAsync());
            var embed = launchBody.RootElement.GetProperty("embedUrl").GetString()!;
            var gameHost = new Uri(embed).Host;
            Assert.StartsWith("g-l", gameHost);
            Assert.NotEqual(legacyHost, gameHost);
            Assert.StartsWith($"http://{gameHost}:80/__launch#ticket=", embed);
            var startingPage = await GameGetAsync(client, gameHost, "/__launch");
            Assert.Equal(HttpStatusCode.OK, startingPage.StatusCode);
            var startingHtml = await startingPage.Content.ReadAsStringAsync();
            Assert.Contains("<meta name=\"color-scheme\" content=\"dark\">", startingHtml);
            Assert.Contains("background:#000", startingHtml);
            Assert.Contains("Opening artifact…", startingHtml);
            var startingPolicy = startingPage.Headers.GetValues("Content-Security-Policy").Single();
            var scriptNonce = startingPolicy.Split("script-src 'nonce-", 2)[1].Split('\'')[0];
            Assert.Contains($"style-src 'nonce-{scriptNonce}'", startingPolicy);
            Assert.Contains($"<style nonce=\"{scriptNonce}\">", startingHtml);
            Assert.Contains($"<script nonce=\"{scriptNonce}\">", startingHtml);
            Assert.Equal("?1", startingPage.Headers.GetValues("Origin-Agent-Cluster").Single());
            var ticket = embed.Split("#ticket=", 2)[1];
            var redeem = await RedeemAsync(client, gameHost, ticket);
            Assert.Equal(HttpStatusCode.NoContent, redeem.StatusCode);
            Assert.False(redeem.Headers.Contains("X-Ayrport-Story"));
            var cookie = redeem.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
            Assert.StartsWith("ayrport-game=", cookie);
            Assert.Equal(HttpStatusCode.NotFound, (await RedeemAsync(client, gameHost, ticket)).StatusCode);

            var otherHost = $"g-l{Guid.NewGuid():N}.games.localhost";
            Assert.Equal(HttpStatusCode.NotFound,
                (await GameGetAsync(client, otherHost, "/index.html", cookie)).StatusCode);
            var asset = await GameGetAsync(client, gameHost, "/index.html", cookie);
            Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
            Assert.Equal(file, await asset.Content.ReadAsStringAsync());
            Assert.Contains("frame-ancestors http://localhost", asset.Headers.GetValues("Content-Security-Policy").Single());
            Assert.Contains("form-action 'none'", asset.Headers.GetValues("Content-Security-Policy").Single());
            Task<long> SentAsync() => factory.Services.SentAsync(db, workspaceId);
            var delivered = await SentAsync();
            Assert.Equal(Encoding.UTF8.GetByteCount(file), delivered);
            var head = new HttpRequestMessage(HttpMethod.Head, "/index.html");
            head.Headers.Host = gameHost;
            head.Headers.TryAddWithoutValidation("Cookie", cookie);
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(head)).StatusCode);
            Assert.Equal(delivered, await SentAsync());

            // Service-worker registration is denied even for an otherwise authorized asset.
            foreach (var header in new[] { ("Service-Worker", "script"), ("Sec-Fetch-Dest", "serviceworker") })
            {
                var worker = new HttpRequestMessage(HttpMethod.Get, "/index.html");
                worker.Headers.Host = gameHost;
                worker.Headers.Add("Cookie", cookie);
                worker.Headers.Add(header.Item1, header.Item2);
                Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(worker)).StatusCode);
            }
            foreach (var host in new[] { gameHost, legacyHost })
                foreach (var path in new[] { "/api/config", "/robots.txt", "/sitemap.xml" })
                    Assert.Equal(HttpStatusCode.NotFound, (await GameGetAsync(client, host, path, cookie)).StatusCode);

            // If-Range must be resolved before metering, for both stale tags and dates.
            var expectedUsage = delivered;
            foreach (var validator in new[] { "Wed, 21 Oct 2015 07:28:00 GMT", "\"stale\"", "W/" + asset.Headers.ETag!.Tag })
            {
                var staleRange = new HttpRequestMessage(HttpMethod.Get, "/index.html");
                staleRange.Headers.Host = gameHost;
                staleRange.Headers.Add("Cookie", cookie);
                staleRange.Headers.Add("Range", "bytes=0-0");
                staleRange.Headers.Add("If-Range", validator);
                var full = await client.SendAsync(staleRange);
                Assert.Equal(HttpStatusCode.OK, full.StatusCode);
                Assert.Equal(file, await full.Content.ReadAsStringAsync());
                expectedUsage += Encoding.UTF8.GetByteCount(file);
                Assert.Equal(expectedUsage, await SentAsync());
            }
            var matchingRange = new HttpRequestMessage(HttpMethod.Get, "/index.html");
            matchingRange.Headers.Host = gameHost;
            matchingRange.Headers.Add("Cookie", cookie);
            matchingRange.Headers.Add("Range", "bytes=0-0");
            matchingRange.Headers.Add("If-Range", asset.Headers.ETag!.Tag);
            var partial = await client.SendAsync(matchingRange);
            Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
            Assert.Equal(file[..1], await partial.Content.ReadAsStringAsync());
            Assert.Equal(expectedUsage + 1, await SentAsync());

            var create = new HttpRequestMessage(HttpMethod.Put, $"/api/games/{gameId}/saves/main")
            {
                Content = JsonContent.Create(new { data = new { level = 1 }, requestKey = "create-main" })
            };
            create.Headers.TryAddWithoutValidation("If-None-Match", "*");
            var created = await client.SendAsync(create);
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            var revision = created.Headers.ETag!.Tag;

            var createReplay = new HttpRequestMessage(HttpMethod.Put, $"/api/games/{gameId}/saves/main")
            {
                Content = JsonContent.Create(new { data = new { level = 1 }, requestKey = "create-main" })
            };
            createReplay.Headers.TryAddWithoutValidation("If-None-Match", "*");
            var replayedCreate = await client.SendAsync(createReplay);
            Assert.Equal(HttpStatusCode.OK, replayedCreate.StatusCode);
            Assert.Equal(revision, replayedCreate.Headers.ETag!.Tag);

            var reusedCreateKey = new HttpRequestMessage(HttpMethod.Put, $"/api/games/{gameId}/saves/main")
            {
                Content = JsonContent.Create(new { data = new { level = 99 }, requestKey = "create-main" })
            };
            reusedCreateKey.Headers.TryAddWithoutValidation("If-None-Match", "*");
            Assert.Equal(HttpStatusCode.Conflict,
                (await client.SendAsync(reusedCreateKey)).StatusCode);

            var saves = await client.GetAsync($"/api/games/{gameId}/saves");
            Assert.Equal(HttpStatusCode.OK, saves.StatusCode);
            using var savesBody = JsonDocument.Parse(await saves.Content.ReadAsStringAsync());
            Assert.Single(savesBody.RootElement.EnumerateArray());
            Assert.Equal("main", savesBody.RootElement[0].GetProperty("slot").GetString());

            var save = await client.GetAsync($"/api/games/{gameId}/saves/main");
            Assert.Equal(HttpStatusCode.OK, save.StatusCode);
            Assert.Equal(revision, save.Headers.ETag!.Tag);
            using var saveBody = JsonDocument.Parse(await save.Content.ReadAsStringAsync());
            Assert.Equal(1, saveBody.RootElement.GetProperty("data").GetProperty("level").GetInt32());

            var update = new HttpRequestMessage(HttpMethod.Put, $"/api/games/{gameId}/saves/main")
            {
                Content = JsonContent.Create(new { data = new { level = 2 }, requestKey = "update-main" })
            };
            update.Headers.TryAddWithoutValidation("If-Match", revision);
            var updated = await client.SendAsync(update);
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            Assert.NotEqual(revision, updated.Headers.ETag!.Tag);

            var updateReplay = new HttpRequestMessage(HttpMethod.Put, $"/api/games/{gameId}/saves/main")
            {
                Content = JsonContent.Create(new { data = new { level = 2 }, requestKey = "update-main" })
            };
            updateReplay.Headers.TryAddWithoutValidation("If-Match", revision);
            var replayedUpdate = await client.SendAsync(updateReplay);
            Assert.Equal(HttpStatusCode.OK, replayedUpdate.StatusCode);
            Assert.Equal(updated.Headers.ETag!.Tag, replayedUpdate.Headers.ETag!.Tag);

            var stale = new HttpRequestMessage(HttpMethod.Put, $"/api/games/{gameId}/saves/main")
            {
                Content = JsonContent.Create(new { data = new { level = 3 } })
            };
            stale.Headers.TryAddWithoutValidation("If-Match", revision);
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.SendAsync(stale)).StatusCode);

            var staleDelete = new HttpRequestMessage(HttpMethod.Delete, $"/api/games/{gameId}/saves/main");
            staleDelete.Headers.TryAddWithoutValidation("If-Match", revision);
            Assert.Equal(HttpStatusCode.PreconditionFailed,
                (await client.SendAsync(staleDelete)).StatusCode);

            accounts.Publish(workspaceId, DateTimeOffset.UtcNow.AddSeconds(-1));
            Assert.Equal(HttpStatusCode.NotFound,
                (await GameGetAsync(client, gameHost, "/index.html", cookie)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound,
                (await client.GetAsync($"/api/games/{gameId}/saves/main")).StatusCode);

            var offlineList = await client.GetAsync("/api/me/saves");
            Assert.Equal(HttpStatusCode.OK, offlineList.StatusCode);
            using (var offlineListBody = JsonDocument.Parse(await offlineList.Content.ReadAsStringAsync()))
            {
                var rows = offlineListBody.RootElement.EnumerateArray().ToArray();
                Assert.Single(rows);
                Assert.Equal(gameId, rows[0].GetProperty("gameId").GetGuid());
                Assert.Equal("main", rows[0].GetProperty("slot").GetString());
            }
            var offlineSave = await client.GetAsync($"/api/me/saves/{gameId}/main");
            Assert.Equal(HttpStatusCode.OK, offlineSave.StatusCode);
            Assert.Equal(updated.Headers.ETag!.Tag, offlineSave.Headers.ETag!.Tag);
            using (var offlineSaveBody = JsonDocument.Parse(await offlineSave.Content.ReadAsStringAsync()))
                Assert.Equal(2, offlineSaveBody.RootElement.GetProperty("data")
                    .GetProperty("level").GetInt32());

            var export = await client.GetAsync("/api/me/saves/export");
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
            Assert.Equal("attachment", export.Content.Headers.ContentDisposition?.DispositionType);
            using (var exportBody = JsonDocument.Parse(await export.Content.ReadAsStringAsync()))
            {
                var rows = exportBody.RootElement.GetProperty("saves").EnumerateArray().ToArray();
                Assert.Single(rows);
                Assert.Equal(gameId, rows[0].GetProperty("gameId").GetGuid());
                Assert.Equal(2, rows[0].GetProperty("data").GetProperty("level").GetInt32());
            }
            var staleAccountDelete = new HttpRequestMessage(HttpMethod.Delete,
                $"/api/me/saves/{gameId}/main");
            staleAccountDelete.Headers.TryAddWithoutValidation("If-Match", revision);
            Assert.Equal(HttpStatusCode.PreconditionFailed,
                (await client.SendAsync(staleAccountDelete)).StatusCode);
            var accountDelete = new HttpRequestMessage(HttpMethod.Delete,
                $"/api/me/saves/{gameId}/main");
            accountDelete.Headers.TryAddWithoutValidation("If-Match", updated.Headers.ETag!.Tag);
            Assert.Equal(HttpStatusCode.NoContent,
                (await client.SendAsync(accountDelete)).StatusCode);
            var deletedList = await client.GetAsync("/api/me/saves");
            using (var deletedBody = JsonDocument.Parse(await deletedList.Content.ReadAsStringAsync()))
                Assert.Empty(deletedBody.RootElement.EnumerateArray());
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Games.Where(g => g.Id == gameId).ExecuteDeleteAsync();
            await db.Downloads.Where(u => u.WorkspaceId == workspaceId)
                .ExecuteDeleteAsync();
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static Task<HttpResponseMessage> GameGetAsync(HttpClient client, string host,
        string path, string? cookie = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Host = host;
        if (cookie is not null) request.Headers.TryAddWithoutValidation("Cookie", cookie);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> RedeemAsync(HttpClient client, string host, string ticket)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/__session")
        {
            Content = JsonContent.Create(new { ticket })
        };
        request.Headers.Host = host;
        return client.SendAsync(request);
    }
}
