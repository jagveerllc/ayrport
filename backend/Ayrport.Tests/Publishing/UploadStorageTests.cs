using System.Net;
using System.Security.Cryptography;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Google;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Publishing;

/// <summary>Files stream into the bucket without touching the disk; only joined parts take a turn in /tmp.</summary>
public sealed class UploadStorageTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(4096)]
    [InlineData(300_000)]
    public async Task A_package_reaches_the_bucket_as_it_arrives_with_its_size_and_digest(int size)
    {
        var bytes = RandomNumberGenerator.GetBytes(size);
        var bucket = new Bucket();
        var id = Guid.NewGuid();

        var stored = await Storage(bucket).StoreAsync(id, new Trickle(bytes), size, CancellationToken.None);

        Assert.Equal(new StoredPackage(PackageStoreOutcome.Stored, size,
            Convert.ToHexStringLower(SHA256.HashData(bytes)), GcsWorkStorage.SourceKey(id)), stored);
        Assert.Equal(bytes, bucket.Objects[GcsWorkStorage.SourceKey(id)]);
        Assert.False(bucket.Seekable);
    }

    [Fact]
    public async Task An_empty_or_oversized_body_leaves_no_object()
    {
        var bucket = new Bucket();
        var storage = Storage(bucket);
        Assert.Equal(PackageStoreOutcome.Empty,
            (await storage.StoreAsync(Guid.NewGuid(), Stream.Null, 10, CancellationToken.None)).Outcome);
        Assert.Equal(PackageStoreOutcome.TooLarge,
            (await storage.StoreAsync(Guid.NewGuid(), new Trickle(new byte[9000]), 8999, CancellationToken.None)).Outcome);
        Assert.Empty(bucket.Objects);
        Assert.Empty(bucket.Deleted);
    }

    [Fact]
    public async Task A_failed_upload_removes_what_the_bucket_may_have_kept_and_still_fails()
    {
        var bucket = new Bucket { Fail = new HttpRequestException("reset") };
        var id = Guid.NewGuid();
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Storage(bucket).StorePartAsync(id, new MemoryStream([1]), 10, CancellationToken.None));
        Assert.Equal([GcsWorkStorage.PartKey(id)], bucket.Deleted);
    }

    [Fact]
    public async Task Joining_parts_waits_for_a_turn_and_gives_up_after_a_while()
    {
        using var scratch = new AssemblyScratch();
        var turns = new List<IDisposable?>();
        for (var i = 0; i < AssemblyScratch.Concurrent; i++)
            turns.Add(await scratch.EnterAsync(TimeSpan.Zero, CancellationToken.None));
        Assert.DoesNotContain(null, turns);
        Assert.Null(await scratch.EnterAsync(TimeSpan.FromMilliseconds(10), CancellationToken.None));

        var waiting = scratch.EnterAsync(TimeSpan.FromMinutes(1), CancellationToken.None);
        turns[0]!.Dispose();
        turns[0]!.Dispose();
        using var next = await waiting;
        Assert.NotNull(next);
        // Disposing twice gave back one turn, not two.
        Assert.Null(await scratch.EnterAsync(TimeSpan.Zero, CancellationToken.None));
    }

    [Fact]
    public async Task A_draft_takes_a_file_of_a_version_within_the_bucket()
    {
        var (bucket, release, id) = (new Bucket(), Guid.NewGuid(), Guid.NewGuid());
        await using var services = new ServiceCollection().AddSingleton<IProcessingStorage>(bucket).BuildServiceProvider();
        var drafts = new DraftFileStorage(services, Options.Create(new StorageOptions { Mode = StorageMode.Gcs }));
        var file = new StoredFile("", 1, release, "sounds/a.mp3");

        Assert.False(await drafts.TakeAsync(id, file));
        bucket.Objects[$"releases/{release:N}/sounds/a.mp3"] = [7];
        Assert.True(await drafts.TakeAsync(id, file));
        Assert.Equal([7], bucket.Objects[$"drafts/{id:N}"]);
    }

    private static PackageUploadStorage Storage(Bucket bucket) => new(
        Options.Create(new StorageOptions { Mode = StorageMode.Gcs }),
        Options.Create(new ProcessingOptions { Mode = ProcessingMode.Job }),
        new HostingEnvironment { EnvironmentName = Environments.Production },
        new ServiceCollection().AddSingleton<IProcessingStorage>(bucket).BuildServiceProvider(), new AssemblyScratch());

    /// <summary>A body that arrives a little at a time.</summary>
    private sealed class Trickle(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 1000)], cancellationToken);
    }

    private sealed class Bucket : IProcessingStorage
    {
        public Dictionary<string, byte[]> Objects { get; } = [];
        public List<string> Deleted { get; } = [];
        public Exception? Fail { get; init; }
        public bool Seekable { get; private set; } = true;
        public string UploadBucket => "uploads";
        public string ReleaseBucket => "releases";

        public async Task UploadAsync(string bucket, string key, Stream content, string contentType, CancellationToken ct)
        {
            Seekable = content.CanSeek;
            if (Fail is not null) throw Fail;
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, ct);
            Objects[key] = copy.ToArray();
        }

        public Task DeleteAsync(string bucket, string key, CancellationToken ct)
        {
            Deleted.Add(key);
            return Task.CompletedTask;
        }

        public Task DownloadAsync(string bucket, string key, Stream destination, CancellationToken ct,
            long? start = null, long? end = null) => throw new NotSupportedException();
        public Task CopyAsync(string bucket, string from, string to, CancellationToken ct)
        {
            Objects[to] = Objects.TryGetValue(from, out var bytes) ? bytes
                : throw new GoogleApiException("storage") { HttpStatusCode = HttpStatusCode.NotFound };
            return Task.CompletedTask;
        }
        public Task<string> SignReadAsync(string bucket, string key, TimeSpan ttl, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<string> SignWriteAsync(string bucket, string key, TimeSpan ttl, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task DeleteReleaseAsync(Guid releaseId, CancellationToken ct) => throw new NotSupportedException();
    }
}
