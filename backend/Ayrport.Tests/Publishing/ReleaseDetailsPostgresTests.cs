using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Publishing;

/// <summary>
/// A release's version label and notes through the API: the label given with the upload reaches the release the
/// processing worker commits. Creators can update the label and notes independently.
/// </summary>
public sealed class ReleaseDetailsPostgresTests
{
    [PostgresFact]
    public async Task An_uploads_version_reaches_its_release_and_remains_editable()
    {
        await using var fixture = await Fixture.CreateAsync();
        var work = await fixture.AddWorkAsync();
        var studio = $"/api/workspaces/{fixture.WorkspaceId}/works/{work}";

        // A label that isn't one line of at most 40 characters is refused before anything is stored.
        var refused = await fixture.UploadAsync($"{studio}/uploads?version={new string('v', 41)}");
        await AssertProblemAsync(refused, HttpStatusCode.BadRequest, "invalid-request");
        Assert.False(await fixture.Db.WorkUploads.AnyAsync(u => u.WorkId == work));

        var accepted = await fixture.UploadAsync($"{studio}/uploads?version=%20v1.4.0%20");
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var upload = (await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await fixture.ProcessAsync(upload);
        var release = await fixture.Db.WorkReleases.AsNoTracking().SingleAsync(r => r.Id == upload);
        Assert.Equal(("v1.4.0", (string?)null), (release.Version, release.Notes));

        var listed = Assert.Single(await fixture.Client.GetFromJsonAsync<JsonElement[]>($"{studio}/releases") ?? []);
        Assert.Equal("v1.4.0", listed.GetProperty("version").GetString());
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("notes").ValueKind);
        Assert.False(listed.TryGetProperty("detailsLocked", out _));

        await AssertProblemAsync(await fixture.Client.PatchAsJsonAsync($"{studio}/releases/{upload}", new { }),
            HttpStatusCode.BadRequest, "invalid-request");
        await AssertProblemAsync(await fixture.Client.PatchAsJsonAsync($"{studio}/releases/{Guid.NewGuid()}",
            new { notes = "Hi" }), HttpStatusCode.NotFound, "release-not-found");
        var edited = await fixture.Client.PatchAsJsonAsync($"{studio}/releases/{upload}",
            new { notes = "Faster loading.\r\nTwo new levels." });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var view = await edited.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("v1.4.0", "Faster loading.\nTwo new levels."),
            (view.GetProperty("version").GetString(), view.GetProperty("notes").GetString()));

        Assert.Equal(HttpStatusCode.OK, (await fixture.Client.PatchAsJsonAsync($"{studio}/releases/{upload}",
            new { version = "v1.4.1" })).StatusCode);
        listed = Assert.Single(await fixture.Client.GetFromJsonAsync<JsonElement[]>($"{studio}/releases") ?? []);
        Assert.Equal(("v1.4.1", "Faster loading.\nTwo new levels."),
            (listed.GetProperty("version").GetString(), listed.GetProperty("notes").GetString()));
        Assert.False(listed.TryGetProperty("reviewStatus", out _));
    }

    [PostgresFact]
    public async Task The_work_page_shows_its_active_releases_version_and_notes()
    {
        await using var fixture = await Fixture.CreateAsync();
        var work = await fixture.AddWorkAsync();
        var studio = $"/api/workspaces/{fixture.WorkspaceId}/works/{work}";
        var labelled = (await (await fixture.UploadAsync($"{studio}/uploads?version=v2.1"))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await fixture.ProcessAsync(labelled);
        var plain = (await (await fixture.UploadAsync($"{studio}/uploads"))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await fixture.ProcessAsync(plain);
        Assert.Equal(HttpStatusCode.OK, (await fixture.Client.PatchAsJsonAsync($"{studio}/releases/{labelled}",
            new { notes = "Two new levels.\r\nFaster loading." })).StatusCode);

        async Task<JsonElement> ReleaseOnPageAsync(Guid active)
        {
            await fixture.Db.Works.Where(g => g.Id == work)
                .ExecuteUpdateAsync(set => set.SetProperty(g => g.ActiveReleaseId, active));
            var page = await fixture.Client.GetFromJsonAsync<JsonElement>($"/api/works/{work}?preview=true");
            return page.GetProperty("release");
        }

        // The active release's label and notes, plain text with its line breaks.
        var release = await ReleaseOnPageAsync(labelled);
        Assert.Equal(("v2.1", "Two new levels.\nFaster loading."),
            (release.GetProperty("version").GetString(), release.GetProperty("notes").GetString()));
        // A release with neither has nothing to show.
        Assert.Equal(JsonValueKind.Null, (await ReleaseOnPageAsync(plain)).ValueKind);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, problem.RootElement.GetProperty("code").GetString());
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private const string Publisher = "release-details-publisher";

        public required WebApplicationFactory<Program> Factory { get; init; }
        public required HttpClient Client { get; init; }
        public required IServiceScope Scope { get; init; }
        public required AyrportDbContext Db { get; init; }
        public required string WorkspaceId { get; init; }
        public required string Root { get; init; }

        public static async Task<Fixture> CreateAsync()
        {
            var connection = PostgresFactAttribute.ServerConnectionString;
            await using (var migration = new AyrportDbContext(
                new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(connection).Options))
                await migration.Database.MigrateAsync();
            var root = Path.Combine(Path.GetTempPath(), "ayrport-release-details-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var factory = new AyrportApiFactory(new()
            {
                ["ConnectionStrings:Database"] = connection,
                ["Storage:Mode"] = "local",
                ["Storage:Root"] = root,
                ["Processing:Mode"] = "local",
                ["Processing:ProcessorPath"] = Path.Combine(AppContext.BaseDirectory, "Ayrport.Processor.dll"),
            }, configure: builder => builder.UseTestSubject(Publisher));
            var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            var workspaceId = factory.Accounts!.Personal(Publisher);
            factory.Accounts!.Publish(workspaceId);
            return new Fixture
            {
                Factory = factory, Client = client, Scope = scope, Db = db, WorkspaceId = workspaceId, Root = root
            };
        }

        public async Task<Guid> AddWorkAsync()
        {
            var id = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            Db.Works.Add(new WorkRecord
            {
                Id = id, WorkspaceId = WorkspaceId, Slug = "notes-" + id.ToString("N"), Title = "Notes",
                Description = "Test", Audience = WorkAudience.Public, CreatedAt = now, UpdatedAt = now
            });
            await Db.SaveChangesAsync();
            return id;
        }

        public Task<HttpResponseMessage> UploadAsync(string url)
        {
            var content = new ByteArrayContent(Package());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
            request.Headers.Add("Ayrport-Release-Schema", "3");
            return Client.SendAsync(request);
        }

        /// <summary>Runs the local processing worker until the upload has its result.</summary>
        public async Task ProcessAsync(Guid upload)
        {
            var worker = ActivatorUtilities.CreateInstance<LocalProcessingWorker>(Factory.Services);
            await worker.StartAsync(CancellationToken.None);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                while (await Db.WorkUploads.AsNoTracking().AnyAsync(u => u.Id == upload &&
                    (u.Status == WorkUploadStatus.Pending || u.Status == WorkUploadStatus.Processing), timeout.Token))
                    await Task.Delay(100, timeout.Token);
            }
            finally { await worker.StopAsync(CancellationToken.None); }
            Assert.Equal(WorkUploadStatus.Ready,
                (await Db.WorkUploads.AsNoTracking().SingleAsync(u => u.Id == upload)).Status);
        }

        private static byte[] Package()
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var writer = new StreamWriter(zip.CreateEntry("index.html").Open())) writer.Write("<html>game</html>");
                using var manifest = new StreamWriter(zip.CreateEntry("ayrport-game.json").Open());
                manifest.Write(Ayrport.Application.Works.ArtifactOutput.DefaultManifest);
            }
            return stream.ToArray();
        }

        public async ValueTask DisposeAsync()
        {
            Db.ChangeTracker.Clear();
            await Db.WorkUploads.Where(u => u.WorkspaceId == WorkspaceId).ExecuteDeleteAsync();
            await Db.Works.Where(g => g.WorkspaceId == WorkspaceId).ExecuteDeleteAsync();
            Scope.Dispose();
            Client.Dispose();
            await Factory.DisposeAsync();
            Directory.Delete(Root, recursive: true);
        }
    }
}
