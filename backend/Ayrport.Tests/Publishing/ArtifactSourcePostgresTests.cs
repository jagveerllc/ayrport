using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;
using Ayrport.Processor;
using Ayrport.Tests.Media;
using Ayrport.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Ayrport.Tests.Media.GameMediaApi;

namespace Ayrport.Tests.Publishing;

public sealed class ArtifactSourcePostgresTests
{
    private const string Manifest = """{"schemaVersion":3,"runtime":"web","entrypoint":"index.html"}""";
    private const string Page = "<h1>Evening light</h1>";
    private const string AssetPath = "assets/data.bin";

    private static JsonElement Project(string? hash = null)
    {
        var files = new List<object>
        {
            new { path = "index.html", text = Page },
            new { path = GamePackageManifest.FileName, text = Manifest }
        };
        if (hash != null) files.Add(new { path = AssetPath, sha256 = hash });
        return JsonSerializer.SerializeToElement(new { kit = "artifact-v1", recipe = "static-v1", files });
    }

    private static byte[] Archive(byte[] asset)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, byte[] content)
            {
                using var file = zip.CreateEntry(path).Open();
                file.Write(content);
            }

            Add("index.html", Encoding.UTF8.GetBytes(Page));
            Add(GamePackageManifest.FileName, Encoding.UTF8.GetBytes(Manifest));
            Add(AssetPath, asset);
        }
        return bytes.ToArray();
    }

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<T>())!;
        }
    }

    [Fact]
    public void Static_output_must_match_the_approved_files_byte_for_byte()
    {
        static ProcessedFile TextFile(string path, string text) =>
            new(path, Encoding.UTF8.GetByteCount(text), Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
        var page = TextFile("index.html", Page);
        var manifest = TextFile(GamePackageManifest.FileName, Manifest);
        var asset = TextFile(AssetPath, "sound");
        var project = Project(asset.Sha256).GetRawText();
        bool Matches(params ProcessedFile[] files) => ArtifactOutput.Matches("static-v1/full", project, files);
        Assert.True(Matches(page, asset, manifest));
        var minimal = JsonSerializer.Serialize(new
        {
            kit = "artifact-v1", recipe = "static-v1", files = new[] { new { path = "index.html", text = Page } }
        });
        Assert.True(ArtifactOutput.Matches("static-v1/full", minimal,
            [page, TextFile(GamePackageManifest.FileName, Manifest + "\n")]));
        Assert.False(ArtifactOutput.Matches("static-v1/full", minimal, [page, manifest]));
        Assert.False(Matches(page, manifest));
        Assert.False(Matches(page, asset, manifest, TextFile("stray", "other")));
        Assert.False(Matches(TextFile(page.Path, Page + "!"), asset, manifest));
        Assert.False(Matches(page, asset with { Path = "assets/other.bin" }, manifest));
        Assert.False(Matches(page, TextFile(AssetPath, "switch"), manifest));
    }

    [Fact]
    public void Invalid_kit_cannot_bypass_validation()
    {
        using var input = JsonDocument.Parse("""{"kit":"\uDFFF"}""");
        Assert.False(ArtifactProject.Valid(input.RootElement));
        Assert.Null(ArtifactProject.CompilerFor(input.RootElement));
    }

    [PostgresFact]
    public async Task Only_the_matching_artifact_revision_can_be_pinned_and_recovered()
    {
        await using var api = await GameMediaApi.StartAsync();
        await using var server = api.KeyServer(settings: new() { ["Projects:Enabled"] = "true" });
        await using var host = server.WithWebHostBuilder(builder => builder.UseTestSubject(Owner));
        using var client = host.CreateClient();
        var games = $"/api/workspaces/{api.WorkspaceId}/games";
        var body = new { kind = "game", title = "Evening light", initialDraft = Project() };
        using var create = new HttpRequestMessage(HttpMethod.Post, games) { Content = JsonContent.Create(body) };
        create.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var id = (await Read<JsonElement>(await client.SendAsync(create))).GetProperty("id").GetGuid();
        var title = $"{games}/{id}";
        var draft = await Read<WorkDraft>(await client.GetAsync(title + "/draft"));
        Assert.True(JsonElement.DeepEquals(body.initialDraft, draft.Content));
        Assert.Empty(draft.Files);

        async Task<HttpResponseMessage> Save(Guid revision, JsonElement content, string[] files, string counter = "0")
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, title + "/draft")
            {
                Content = JsonContent.Create(new { revision, content, files })
            };
            request.Headers.Add("If-Ayrport-Release-Revision", counter);
            return await client.SendAsync(request);
        }

        byte[] asset = [0, 128, 240, 255];
        var sha = Convert.ToHexStringLower(SHA256.HashData(asset));
        var file = title + "/draft/files/" + sha;
        var project = Project(sha);
        Assert.Equal(HttpStatusCode.Conflict, (await Save(draft.Revision, project, [sha])).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync(file, new ByteArrayContent(asset))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(draft.Revision, project, [])).StatusCode);
        var edit = await Read<SavedDraft>(await Save(draft.Revision, project, [sha]));
        Assert.Equal(HttpStatusCode.Conflict, (await Save(draft.Revision, Project(), [])).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Save(edit.Revision, Project(), [], "1")).StatusCode);

        var zip = Archive(asset);
        async Task<HttpResponseMessage> Upload(string mode = "full", bool schema = true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, title + "/uploads") { Content = new ByteArrayContent(zip) };
            request.Content.Headers.ContentType = new("application/zip");
            request.Headers.Add("If-Ayrport-Release-Revision", "0");
            request.Headers.Add("If-Ayrport-Draft-Revision", edit.Revision.ToString());
            request.Headers.Add("Ayrport-Project-Mode", mode);
            if (schema) request.Headers.Add("Ayrport-Release-Schema", "3");
            return await client.SendAsync(request);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await Upload()).StatusCode);
        await ProjectSourcesPostgresTests.Tested(api, client, id, edit.Revision, 0);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload("free")).StatusCode);
        var old = await Upload(schema: false);
        Assert.Equal(HttpStatusCode.BadRequest, old.StatusCode);
        Assert.Contains("Ayrport-Release-Schema: 3", await old.Content.ReadAsStringAsync());
        Assert.False(await api.DbAsync(db => db.ProjectSources.AnyAsync()));
        var upload = await Read<UploadView>(await Upload());
        Assert.Equal(upload.Id, (await Read<UploadView>(await Upload())).Id);
        var source = $"{title}/releases/{upload.Id}/source";
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(source)).StatusCode);

        // An editor can detach the file after submission without changing the reserved version.
        var newer = await Read<SavedDraft>(await Save(edit.Revision, Project(), []));
        await api.DbAsync(db => db.WorkDraftFiles.ExecuteUpdateAsync(set =>
            set.SetProperty(f => f.ExpiresAt, DateTimeOffset.UtcNow.AddHours(-2))));
        Assert.Equal(0, await api.Services.GetRequiredService<DraftFileCleanup>().SweepAsync(default));
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            var row = await db.GameUploads.AsNoTracking().SingleAsync();
            Assert.Equal(3, row.ReleaseSchema);
            Assert.True(await UploadTransitions.StartAsync(db, row.Id, row.Status, null, DateTimeOffset.UtcNow, default));
            var output = Path.Combine(api.Root, "processed");
            await GamePackageProcessor.ProcessAsync(Path.Combine(api.Root, row.ArchivePath), output);
            var package = await ProcessedOutputVerifier.VerifyAsync(output, row.ArchiveSha256);
            var committer = ReleaseCommitter.For(scope.ServiceProvider, TimeProvider.System, NullLogger.Instance);
            await using var transaction = await db.Database.BeginTransactionAsync();
            await committer.CommitAsync(row, package, new Dictionary<string, long>(), "processed", new(null, true), default);
            await transaction.CommitAsync();
        }

        await using var viewer = server.WithWebHostBuilder(builder => builder.UseTestSubject(Viewer));
        using var player = viewer.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync(source)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await player.GetAsync(file)).StatusCode);
        var snapshot = await Read<ProjectSource>(await client.GetAsync(source));
        Assert.Equal(("static-v1", "full"), (snapshot.Compiler, snapshot.Mode));
        Assert.Equal(edit.Revision, snapshot.Revision);
        Assert.True(JsonElement.DeepEquals(project, snapshot.Content));
        Assert.Equal(sha, Assert.Single(snapshot.Files));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(zip)), snapshot.OutputSha256);
        Assert.Equal(asset, await client.GetByteArrayAsync(file));
        Assert.Equal(HttpStatusCode.Conflict, (await Save(newer.Revision, snapshot.Content, snapshot.Files)).StatusCode);
        var restored = await Read<SavedDraft>(await Save(newer.Revision, snapshot.Content, snapshot.Files, "1"));
        var reopened = await Read<WorkDraft>(await client.GetAsync(title + "/draft"));
        Assert.Equal(restored.Revision, reopened.Revision);
        Assert.Equal(sha, Assert.Single(reopened.Files));
        Assert.True(JsonElement.DeepEquals(project, reopened.Content));
    }
}
