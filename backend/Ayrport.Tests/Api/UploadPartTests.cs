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
using Microsoft.Extensions.Options;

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
                ["Storage:Mode"] = "Local", ["Storage:Root"] = directory.FullName, ["Processing:Mode"] = "Local",
                ["Processing:UploadsPerMinute"] = "100"
            };
            await using var first = new AyrportApiFactory(settings) { Accounts = people.Accounts };
            await using var second = new AyrportApiFactory(settings) { Accounts = people.Accounts };
            using var owner = people.As("publisher");
            var workspace = await PlayableWorks.PersonalAsync(owner);
            var root = $"/api/workspaces/{workspace}";
            await using var db = people.Db();
            people.Accounts.Publish(workspace);
            var work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
            var path = $"{root}/upload-parts";
            using var writer = first.ClientFor(await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write));
            using var peer = second.ClientFor(await TestKeys.MakeAsync(owner, workspace, AgentScopes.Read, AgentScopes.Write));
            using var reader = first.ClientFor(await TestKeys.MakeAsync(owner, workspace));
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync(path, Chunk([1]))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await writer.PostAsync(
                "/api/workspaces/unrelated/upload-parts", Chunk([1]))).StatusCode);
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
            var good = new { partIds = new[] { left, right }, sha256 = Hash(archive) };
            var complete = $"{path}/complete?work={work}";
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(complete, good)).StatusCode);
            foreach (var wrong in new[]
                     {
                         good with { partIds = [right, left] }, good with { sha256 = Hash([7]) }, good with { partIds = [left, left] }
                     })
                Assert.Equal(HttpStatusCode.BadRequest, (await writer.PostAsJsonAsync(complete, wrong)).StatusCode);
            // Who knows the numbers of somebody else's parts has nothing.
            using var stranger = people.As("stranger");
            var elsewhere = await PlayableWorks.PersonalAsync(stranger);
            people.Accounts.Publish(elsewhere);
            using var theirs = first.ClientFor(await TestKeys.MakeAsync(stranger, elsewhere, AgentScopes.Read, AgentScopes.Write));
            using var taken = await theirs.PostAsJsonAsync($"/api/workspaces/{elsewhere}/upload-parts/complete", good);
            Assert.Equal(HttpStatusCode.BadRequest, taken.StatusCode);
            Assert.Contains("A part is missing", await taken.Content.ReadAsStringAsync());
            Assert.False(await db.WorkUploads.AnyAsync());

            using var accepted = await peer.PostAsJsonAsync(complete, good);
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            var upload = await accepted.Content.ReadFromJsonAsync<UploadView>();
            Assert.Equal($"{root}/uploads/{upload!.Id}", accepted.Headers.Location!.OriginalString);
            Assert.Equal("Pending", upload.Status);
            Assert.Equal(archive.Length, upload.Bytes);
            var paths = second.Services.GetRequiredService<StoragePaths>();
            Assert.Empty(Directory.EnumerateFiles(paths.Parts));
            Assert.Equal(archive, await File.ReadAllBytesAsync(paths.Upload(upload.Id)));
            using var replay = await peer.PostAsJsonAsync(complete, good);
            Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
            Assert.Equal(upload, await replay.Content.ReadFromJsonAsync<UploadView>());
            var row = await db.WorkUploads.SingleAsync();
            Assert.Equal((work, good.sha256), (row.WorkId, row.ArchiveSha256));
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

    /// <summary>A build that uploads many titles needs more than a person in Studio, so an installation says how many.</summary>
    [Theory, InlineData(1), InlineData(7)]
    public async Task An_installation_says_how_many_files_a_person_uploads_in_a_minute(int limit)
    {
        await using var host = new AyrportApiFactory(new() { ["Processing:UploadsPerMinute"] = limit.ToString() },
            configure: builder => builder.UseTestSubject("maker"));
        using var client = host.CreateClient();

        for (var n = 0; n < limit; n++)
            Assert.Equal(HttpStatusCode.BadRequest, (await CompleteAsync()).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await CompleteAsync()).StatusCode);

        Task<HttpResponseMessage> CompleteAsync() =>
            client.PostAsJsonAsync("/api/workspaces/studio/upload-parts/complete", new { partIds = Array.Empty<Guid>(), sha256 = "" });
    }

    [Theory, InlineData(0, false), InlineData(1, true), InlineData(600, true), InlineData(601, false)]
    public void The_number_of_uploads_in_a_minute_has_bounds(int uploads, bool valid)
    {
        var result = new ProcessingOptionsValidator(Options.Create(new StorageOptions()))
            .Validate(null, new ProcessingOptions { UploadsPerMinute = uploads });
        Assert.Equal(valid, result.Succeeded);
        if (!valid) Assert.Equal(["Processing:UploadsPerMinute must be 1 to 600."], result.Failures);
    }
}
