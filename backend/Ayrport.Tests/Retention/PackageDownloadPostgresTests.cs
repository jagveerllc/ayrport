using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Text;
using Ayrport.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Ayrport.Tests.Retention.RetentionApi;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Retention;

/// <summary>
/// Editors download a release's validated files as a ZIP, their export before the retention policy removes a
/// build: the studio's access, never on a game's origin, and only ever as an attachment.
/// </summary>
public sealed class PackageDownloadPostgresTests
{
    private static readonly (string Path, string Text)[] Files =
    [
        ("index.html", "<!doctype html><title>Game</title>"),
        ("ayrport-game.json", "{\"schemaVersion\":2,\"runtime\":\"web\",\"entrypoint\":\"index.html\"}"),
        ("assets/levels/one.json", "{\"level\":1}")
    ];

    [PostgresFact]
    public async Task Editors_download_exactly_the_releases_files_also_after_a_lapse_and_while_hidden()
    {
        await using var api = await StartAsync();
        var (game, release) = await api.GameAsync(Files);

        await AssertPackageAsync(api, game, release, Owner);
        api.Lapse();
        await api.HideAsync(game, api.Clock.GetUtcNow());
        await AssertPackageAsync(api, game, release, Member);
    }

    [PostgresFact]
    public async Task Nobody_else_gets_a_package_and_a_game_origin_never_does()
    {
        await using var api = await StartAsync();
        var (game, release) = await api.GameAsync(Files);
        var removed = await api.ReleaseAsync(game);
        await api.DbAsync(db => db.GameReleases.Where(r => r.Id == removed)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.IsValidated, false)));
        var path = Package(api, game, release);

        foreach (var subject in new[] { Viewer, Stranger })
            Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(path, subject)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.GetAsync(path, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(
            $"/api/workspaces/ws_other/games/{game}/releases/{release}/package", Owner)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(Package(api, game, removed), Owner)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(Package(api, game, Guid.NewGuid()), Owner)).StatusCode);
        // A game's origin never reaches /api.
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(path, Owner,
            host: $"g-l{Guid.NewGuid():N}.games.ayrport.localhost")).StatusCode);

        // A retired game is gone for everyone, its editors included.
        await api.DbAsync(db => db.Games.Where(g => g.Id == game)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.RetiredAt, DateTimeOffset.UtcNow)));
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(path, Owner)).StatusCode);
    }

    [PostgresFact]
    public async Task With_object_storage_the_package_streams_from_the_release_bucket_and_a_failure_aborts_it()
    {
        var storage = new MemoryStorage();
        await using var api = await StartAsync(new()
        {
            ["Storage:Mode"] = "gcs", ["Storage:UploadBucket"] = "uploads", ["Storage:ReleaseBucket"] = "releases"
        }, services => services.AddSingleton<IProcessingStorage>(storage));
        var (game, release) = await api.GameAsync(Files);
        foreach (var (path, text) in Files)
            storage.Put("releases", GcsGameStorage.ReleaseKey(release, path), Encoding.UTF8.GetBytes(text));

        await AssertPackageAsync(api, game, release, Owner);

        // A file that can't be read once the response has started: the download fails instead of looking whole.
        storage.Remove("releases", GcsGameStorage.ReleaseKey(release, "ayrport-game.json"));
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var response = await api.GetAsync(Package(api, game, release), Owner);
            await using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync(), ZipArchiveMode.Read);
            foreach (var entry in zip.Entries)
                await (await entry.OpenAsync()).CopyToAsync(Stream.Null);
        });
    }

    private static string Package(RetentionApi api, Guid game, Guid release) =>
        $"{api.Studio(game)}/releases/{release}/package";

    private static async Task AssertPackageAsync(RetentionApi api, Guid game, Guid release, string subject)
    {
        using var response = await api.GetAsync(Package(api, game, release), subject);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Matches("^retained-[0-9a-f]{8}-[0-9a-f]{12}\\.zip$",
            response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal(["nosniff"], response.Headers.GetValues("X-Content-Type-Options"));
        Assert.Equal("sandbox; default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.True(response.Headers.CacheControl?.NoStore);
        await using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync(), ZipArchiveMode.Read);
        var entries = new Dictionary<string, string>();
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(await entry.OpenAsync());
            entries[entry.FullName] = await reader.ReadToEndAsync();
        }
        Assert.Equal(Files.ToDictionary(f => f.Path, f => f.Text), entries);
    }

    private sealed class MemoryStorage : IProcessingStorage
    {
        private readonly ConcurrentDictionary<string, byte[]> objects = new();
        public string UploadBucket => "uploads";
        public string ReleaseBucket => "releases";

        public async Task DeleteUnclaimedCopiesAsync(Guid uploadId, CancellationToken ct)
        {
            foreach (var prefix in new[] { GcsGameStorage.ReleaseKey(uploadId, ""), ReleaseEncodings.ObjectKey(uploadId, "") })
                foreach (var key in objects.Keys.Where(k => k.StartsWith(ReleaseBucket + "/" + prefix, StringComparison.Ordinal)))
                    await DeleteAsync(ReleaseBucket, key[(ReleaseBucket.Length + 1)..], ct);
        }

        public void Put(string bucket, string key, byte[] bytes) => objects[bucket + "/" + key] = bytes;
        public void Remove(string bucket, string key) => objects.TryRemove(bucket + "/" + key, out _);

        public async Task UploadAsync(string bucket, string key, Stream content, string contentType,
            CancellationToken ct)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, ct);
            Put(bucket, key, copy.ToArray());
        }

        public Task DownloadAsync(string bucket, string key, Stream destination, CancellationToken ct,
            long? start = null, long? end = null) =>
            objects.TryGetValue(bucket + "/" + key, out var bytes)
                ? destination.WriteAsync(bytes, ct).AsTask()
                : throw new IOException("No such object.");

        public Task<string> SignReadAsync(string bucket, string key, TimeSpan ttl, CancellationToken ct) =>
            Task.FromResult($"https://storage.test/{bucket}/{key}?read");

        public Task<string> SignWriteAsync(string bucket, string key, TimeSpan ttl, CancellationToken ct) =>
            Task.FromResult($"https://storage.test/{bucket}/{key}?write");

        public Task DeleteAsync(string bucket, string key, CancellationToken ct)
        {
            Remove(bucket, key);
            return Task.CompletedTask;
        }
    }
}
