using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Api;

public sealed class UploadPartTests
{
    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static ByteArrayContent Chunk(byte[] data)
    {
        var content = new ByteArrayContent(data);
        content.Headers.ContentType = new("application/octet-stream");
        return content;
    }

    [PostgresFact]
    public async Task Parts_are_private_and_reassembly_is_ordered_verified_and_retryable_across_replicas()
    {
        await using var people = await TeamPeople.CreateAsync();
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Database"] = people.ConnectionString,
                ["Storage:Mode"] = "Local", ["Storage:Root"] = directory.FullName, ["Processing:Mode"] = "Local"
            };
            await using var first = new AyrportApiFactory(settings) { Accounts = people.Accounts };
            await using var second = new AyrportApiFactory(settings) { Accounts = people.Accounts };
            using var owner = people.As("publisher");
            var workspace = await PlayableWorks.PersonalAsync(owner);
            var root = $"/api/workspaces/{workspace}";
            await using var db = people.Db();
            people.Accounts.Publish(workspace);
            var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
            var other = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Private);
            var path = $"{root}/works/{work}/upload-parts";
            using var writer = first.ClientFor(await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write));
            using var peer = second.ClientFor(await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write));
            using var reader = first.ClientFor(await TestKeys.MakeAsync(owner, workspace));
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync(path, Chunk([1]))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await writer.PostAsync(
                $"/api/workspaces/unrelated/works/{work}/upload-parts", Chunk([1]))).StatusCode);
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await writer.PostAsync(path, new StringContent("a"))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await writer.PostAsync(path, Chunk([]))).StatusCode);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
                (await writer.PostAsync(path, Chunk(new byte[UploadParts.MaxBytes + 1]))).StatusCode);

            async Task<Guid> Part(HttpClient client, byte[] data)
            {
                using var response = await client.PostAsync(path, Chunk(data));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var result = await response.Content.ReadFromJsonAsync<UploadPartView>();
                Assert.Equal(data.Length, result!.Bytes);
                Assert.Equal(Hash(data), result.Sha256);
                return result.PartId;
            }
            var left = await Part(writer, [1, 2, 3]);
            var right = await Part(peer, [4, 5]);
            byte[] archive = [1, 2, 3, 4, 5];
            var good = new { partIds = new[] { left, right }, sha256 = Hash(archive), version = "1.2.3" };
            Assert.False(await db.WorkUploads.AnyAsync());
            var complete = path + "/complete";
            Assert.Equal(HttpStatusCode.BadRequest, (await writer.PostAsJsonAsync(complete, good)).StatusCode);
            foreach (var client in new[] { writer, peer, reader })
                client.DefaultRequestHeaders.Add("Ayrport-Release-Schema", "3");
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(complete, good)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await writer.PostAsJsonAsync(
                $"{root}/works/{other}/upload-parts/complete", good)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await writer.PostAsJsonAsync(complete,
                new { partIds = new[] { right, left }, good.sha256 })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await writer.PostAsJsonAsync(complete,
                new { good.partIds, sha256 = Hash([7]) })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await peer.PostAsJsonAsync(complete,
                new { partIds = new[] { left, left }, good.sha256 })).StatusCode);
            Assert.False(await db.WorkUploads.AnyAsync());

            using var accepted = await peer.PostAsJsonAsync(complete, good);
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            var upload = await accepted.Content.ReadFromJsonAsync<UploadView>();
            Assert.Equal($"{root}/works/{work}/uploads/{upload!.Id}", accepted.Headers.Location!.OriginalString);
            Assert.Equal("Pending", upload.Status);
            Assert.Equal(archive.Length, upload.ArchiveBytes);
            var paths = second.Services.GetRequiredService<StoragePaths>();
            Assert.Empty(Directory.EnumerateFiles(paths.Parts));
            Assert.Equal(archive, await File.ReadAllBytesAsync(paths.Upload(upload.Id)));
            using var replay = await peer.PostAsJsonAsync(complete, good);
            Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
            Assert.Equal(upload, await replay.Content.ReadFromJsonAsync<UploadView>());
            var row = await db.WorkUploads.SingleAsync();
            Assert.Equal("1.2.3", row.Version);
            Assert.Equal(3, row.ReleaseSchema);
            Assert.Equal(good.sha256, row.ArchiveSha256);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task Assembly_enforces_total_bytes_and_a_racing_writer_cannot_replace_the_winner()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await using var host = new AyrportApiFactory(new()
            {
                ["Storage:Mode"] = "Local", ["Storage:Root"] = directory.FullName, ["Processing:Mode"] = "Local"
            });
            using var scope = host.Services.CreateScope();
            var storage = scope.ServiceProvider.GetRequiredService<IPackageUploadStorage>();
            var paths = scope.ServiceProvider.GetRequiredService<StoragePaths>();
            var keys = new[] { Guid.NewGuid(), Guid.NewGuid() };
            var id = Guid.NewGuid();
            foreach (var key in keys)
                await storage.StorePartAsync(key, new MemoryStream([1, 2]), 2, CancellationToken.None);
            var hash = Hash([1, 2, 1, 2]);
            var limited = await storage.AssembleAsync(id, keys, hash, 3, CancellationToken.None);
            Assert.Equal(PackageStoreOutcome.TooLarge, limited.Outcome);
            Assert.False(File.Exists(paths.Upload(id)));
            var both = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
                storage.AssembleAsync(id, keys, hash, 4, CancellationToken.None)));
            Assert.Single(both, result => result.Outcome == PackageStoreOutcome.Stored);
            Assert.Single(both, result => result.Outcome == PackageStoreOutcome.Conflict);
            Assert.Equal(new byte[] { 1, 2, 1, 2 }, await File.ReadAllBytesAsync(paths.Upload(id)));
        }
        finally { directory.Delete(true); }
    }
}
