using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Processor;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Ayrport.Tests.Media.GameMediaApi;

namespace Ayrport.Tests.Publishing;

public sealed class ProjectSourcesPostgresTests
{
    private static JsonElement Project(int seed = 1, string? hash = null)
    {
        var files = new List<object> { new { path = "index.html", text = seed < 0 ? "" : $"Canvas {seed}" } };
        if (hash != null) files.Add(new { path = "file.dat", sha256 = hash });
        return JsonSerializer.SerializeToElement(new { kit = "artifact-v1", recipe = "static-v1", files });
    }

    private static byte[] Archive(byte[]? file = null)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var page = zip.CreateEntry("index.html").Open()) page.Write("Canvas 1"u8);
            using (var json = zip.CreateEntry("ayrport-game.json").Open())
                json.Write(System.Text.Encoding.UTF8.GetBytes(ArtifactOutput.DefaultManifest));
            if (file != null)
            {
                using var data = zip.CreateEntry("file.dat").Open();
                data.Write(file);
            }
        }
        return bytes.ToArray();
    }

    private static Task<HttpResponseMessage> Write(HttpClient client, string path, JsonElement content,
        Guid? revision, string[] files, string counter = "1")
    {
        var request = new HttpRequestMessage(HttpMethod.Put, path + "/draft")
        {
            Content = JsonContent.Create(new { content, revision, files })
        };
        request.Headers.Add("If-Ayrport-Release-Revision", counter);
        return client.SendAsync(request);
    }

    // Lease issuance and redemption are exercised separately in the browser suite.
    internal static async Task Tested(GameMediaApi api, HttpClient client, Guid title, Guid revision, long releaseRevision = 1)
    {
        var test = Guid.NewGuid();
        await api.DbAsync(async db =>
        {
            db.ArtifactTests.Add(new ArtifactTestRecord
            {
                Id = test, WorkspaceId = api.WorkspaceId, GameId = title, Subject = Owner, Revision = revision,
                ReleaseRevision = releaseRevision, TicketHash = new string('a', 64), SessionHash = new string('b', 64),
                ServedAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15)
            });
            return await db.SaveChangesAsync();
        });
        client.DefaultRequestHeaders.Add("If-Ayrport-Build", test.ToString());
    }

    private static Task<HttpResponseMessage> Upload(HttpClient client, string path, Guid revision, byte[] zip, string counter = "1")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path + "/uploads") { Content = new ByteArrayContent(zip) };
        request.Content.Headers.ContentType = new("application/zip");
        request.Headers.Add("If-Ayrport-Release-Revision", counter);
        request.Headers.Add("If-Ayrport-Draft-Revision", revision.ToString());
        request.Headers.Add("Ayrport-Project-Mode", "full");
        request.Headers.Add("Ayrport-Release-Schema", "3");
        return client.SendAsync(request);
    }

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }
    }

    private static void AssertDownload(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.True(response.Headers.CacheControl?.NoStore == true);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Cross-Origin-Resource-Policy")));
        Assert.Contains("sandbox", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
    }

    [PostgresFact]
    public async Task A_starter_and_title_are_created_together_and_retry_preserves_the_shared_draft()
    {
        await using var api = await GameMediaApi.StartAsync();
        var path = $"/api/workspaces/{api.WorkspaceId}/games";
        var project = Project(42);
        var body = new { kind = "game", title = "Snow line", initialDraft = project };
        var requestId = Guid.NewGuid().ToString();
        using var disabled = await api.SendAsync(HttpMethod.Post, path, Owner, JsonContent.Create(body),
            request => request.Headers.Add("Idempotency-Key", requestId));
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);

        await using var server = api.KeyServer(settings: new() { ["Projects:Enabled"] = "true" });
        await using var host = server.WithWebHostBuilder(builder => builder.UseTestSubject(Owner));
        using var client = host.CreateClient();
        using var key = server.ClientFor(await TestKeys.MakeAsync(client, api.WorkspaceId, AgentScopes.Read, AgentScopes.Write));
        key.DefaultRequestHeaders.Add("Idempotency-Key", requestId);
        Assert.Equal(HttpStatusCode.NotFound, (await key.PostAsJsonAsync(path, body)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, body)).StatusCode);
        client.DefaultRequestHeaders.Add("Idempotency-Key", requestId);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, body with { initialDraft = Project(-1) })).StatusCode);

        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["retained_bytes_mb"] = 0 });
        using var full = await client.PostAsJsonAsync(path, body);
        Assert.Equal(HttpStatusCode.PaymentRequired, full.StatusCode);
        Assert.Equal("storage-quota-exceeded", (await full.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.False(await api.DbAsync(db => db.Games.AnyAsync()));
        Assert.False(await api.DbAsync(db => db.WorkDrafts.AnyAsync()));

        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["games"] = 1 });
        async Task<Guid> Create() => (await Read<JsonElement>(await client.PostAsJsonAsync(path, body))).GetProperty("id").GetGuid();
        var id = await Create();
        var title = $"{path}/{id}";
        var draft = await Read<WorkDraft>(await client.GetAsync(title + "/draft"));
        Assert.True(JsonElement.DeepEquals(project, draft.Content));
        Assert.Null(draft.ReleaseId);
        Assert.Empty(draft.Files);
        var edit = await Read<SavedDraft>(await Write(client, title, Project(), draft.Revision, [], "0"));
        Assert.Equal(id, await Create());
        Assert.Equal(edit.Revision, (await Read<WorkDraft>(await client.GetAsync(title + "/draft"))).Revision);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(path, body with { initialDraft = Project() })).StatusCode);
    }

    [PostgresFact]
    public async Task Verified_build_keeps_its_private_inputs_across_later_edits_and_releases_them_on_removal()
    {
        await using var api = await GameMediaApi.StartAsync();
        var id = await api.CreateGameAsync(GameAudience.Public, published: true);
        var path = $"/api/workspaces/{api.WorkspaceId}/games/{id}";
        await using var server = api.KeyServer(settings: new() { ["Projects:Enabled"] = "true" });
        await using var host = server.WithWebHostBuilder(builder => builder.UseTestSubject(Owner));
        using var client = host.CreateClient();
        using var key = server.ClientFor(await TestKeys.MakeAsync(client, api.WorkspaceId, AgentScopes.Read, AgentScopes.Write));
        var file = "private file"u8.ToArray();
        var sha = Convert.ToHexStringLower(SHA256.HashData(file));
        var asset = path + "/draft/files/" + sha;
        Assert.Equal(HttpStatusCode.NotFound, (await api.GetAsync(path + "/draft", Owner)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.SendAsync(HttpMethod.Put, asset, Owner, new ByteArrayContent(file))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Write(client, path, Project(hash: sha), null, [sha])).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(asset, new ByteArrayContent(file))).StatusCode);
        var draft = await Read<SavedDraft>(await Write(client, path, Project(hash: sha), null, [sha]));
        var working = await client.GetFromJsonAsync<WorkDraft>(path + "/draft");
        Assert.Equal(sha, Assert.Single(working!.Files));
        Assert.Equal(draft.Revision, working.Revision);
        // A client editing only the project may omit the file field. An explicit [] detaches it later.
        using var edit = new HttpRequestMessage(HttpMethod.Put, path + "/draft")
        {
            Content = JsonContent.Create(new { content = working.Content, revision = working.Revision })
        };
        edit.Headers.Add("If-Ayrport-Release-Revision", "1");
        draft = await Read<SavedDraft>(await client.SendAsync(edit));
        Assert.Equal(sha, Assert.Single((await client.GetFromJsonAsync<WorkDraft>(path + "/draft"))!.Files));
        await Tested(api, client, id, draft.Revision);
        var zip = Archive(file);
        Assert.False((await Upload(key, path, draft.Revision, zip)).IsSuccessStatusCode);
        Assert.False((await key.GetAsync(path + "/draft")).IsSuccessStatusCode);
        Assert.False((await key.GetAsync(asset)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Upload(client, path, draft.Revision, zip, "0")).StatusCode);
        var initial = await api.DbAsync(db => RetainedStorage.UsedBytesAsync(db, api.WorkspaceId, default));
        var upload = await Read<UploadView>(await Upload(client, path, draft.Revision, zip));
        Assert.Equal(upload.Id, (await Read<UploadView>(await Upload(client, path, draft.Revision, zip))).Id);
        var source = $"{path}/releases/{upload.Id}/source";
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(source)).StatusCode);
        Assert.Equal(initial * 2 - file.Length, await api.DbAsync(db => RetainedStorage.UsedBytesAsync(db, api.WorkspaceId, default)));
        var newer = await Read<SavedDraft>(await Write(client, path, Project(2), draft.Revision, []));
        await api.DbAsync(db => db.WorkDraftFiles.ExecuteUpdateAsync(set =>
            set.SetProperty(f => f.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-2))));
        var cleanup = api.Services.GetRequiredService<DraftFileCleanup>();
        Assert.Equal(0, await cleanup.SweepAsync(default));

        // The same verifier and transactional release commit both processing workers use.
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            var row = await db.GameUploads.AsNoTracking().SingleAsync();
            Assert.True(await UploadTransitions.StartAsync(db, row.Id, row.Status, null, DateTimeOffset.UtcNow, default));
            var output = Path.Combine(api.Root, "processed");
            await GamePackageProcessor.ProcessAsync(Path.Combine(api.Root, row.ArchivePath), output);
            var package = await ProcessedOutputVerifier.VerifyAsync(output, row.ArchiveSha256);
            Assert.Equal(3, package.Files.Count);
            var committer = ReleaseCommitter.For(scope.ServiceProvider, TimeProvider.System, NullLogger.Instance);
            await using var transaction = await db.Database.BeginTransactionAsync();
            await committer.CommitAsync(row, package, new Dictionary<string, long>(), "processed", new(null, true), default);
            await transaction.CommitAsync();
        }
        Assert.False((await key.GetAsync(source)).IsSuccessStatusCode);
        await using var viewer = server.WithWebHostBuilder(builder => builder.UseTestSubject(Viewer));
        using var player = viewer.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync(source)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync(asset)).StatusCode);
        using var export = await client.GetAsync(source);
        AssertDownload(export);
        var saved = await export.Content.ReadFromJsonAsync<ProjectSource>();
        Assert.Equal(draft.Revision, saved!.Revision);
        Assert.Equal(("static-v1", "full"), (saved.Compiler, saved.Mode));
        Assert.True(JsonElement.DeepEquals(Project(hash: sha), saved.Content));
        Assert.Equal(sha, Assert.Single(saved.Files));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(zip)), saved.OutputSha256);
        using var original = await client.GetAsync(asset);
        AssertDownload(original);
        Assert.Equal("application/octet-stream", original.Content.Headers.ContentType!.MediaType);
        Assert.Equal(file, await original.Content.ReadAsByteArrayAsync());
        working = await client.GetFromJsonAsync<WorkDraft>(path + "/draft");
        Assert.Equal(newer.Revision, working!.Revision);
        Assert.Empty(working.Files);
        var reopened = await Read<SavedDraft>(await Write(client, path, saved.Content, newer.Revision, saved.Files, "2"));
        Assert.Equal(sha, Assert.Single((await client.GetFromJsonAsync<WorkDraft>(path + "/draft"))!.Files));
        await Read<SavedDraft>(await Write(client, path, Project(3), reopened.Revision, [], "2"));
        Assert.True((await client.DeleteAsync($"{path}/releases/{upload.Id}")).IsSuccessStatusCode);
        Assert.False(await api.DbAsync(db => db.ProjectSources.AnyAsync()));
        Assert.False(await api.DbAsync(db => db.ProjectSourceFiles.AnyAsync()));
        await api.DbAsync(db => db.WorkDraftFiles.ExecuteUpdateAsync(set =>
            set.SetProperty(f => f.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-2))));
        Assert.Equal(1, await cleanup.SweepAsync(default));
    }

    [PostgresFact]
    public async Task Failed_or_expired_builds_release_quota_and_keep_the_editable_draft()
    {
        await using var api = await GameMediaApi.StartAsync();
        var id = await api.CreateGameAsync(GameAudience.Team, published: false);
        var path = $"/api/workspaces/{api.WorkspaceId}/games/{id}";
        await using var server = api.KeyServer(settings: new() { ["Projects:Enabled"] = "true" });
        await using var host = server.WithWebHostBuilder(builder => builder.UseTestSubject(Owner));
        using var client = host.CreateClient();
        var invalid = JsonSerializer.SerializeToElement(new { format = "game/project.v2" });
        Assert.Equal(HttpStatusCode.BadRequest, (await Write(client, path, invalid, null, [])).StatusCode);
        var draft = await Read<SavedDraft>(await Write(client, path, Project(), null, []));
        await Tested(api, client, id, draft.Revision);
        var zip = Archive();
        api.Accounts.Publish(api.WorkspaceId, limits: new() { ["retained_bytes_mb"] = 0 });
        Assert.Equal(HttpStatusCode.PaymentRequired, (await Upload(client, path, draft.Revision, zip)).StatusCode);
        api.Accounts.Publish(api.WorkspaceId);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(client, path, draft.Revision, [])).StatusCode);
        Assert.False(await api.DbAsync(db => db.ProjectSources.AnyAsync()));
        await Read<UploadView>(await Upload(client, path, draft.Revision, zip));
        var now = DateTimeOffset.UtcNow;
        Assert.Single(await api.DbAsync(db => new RetentionRepository(db).ExpireUploadsAsync(now.AddMinutes(1), now, default)));
        Assert.False(await api.DbAsync(db => db.ProjectSources.AnyAsync()));
        Assert.Equal(draft.Revision, await api.DbAsync(db => db.WorkDrafts.Select(d => d.Revision).SingleAsync()));
    }
}
