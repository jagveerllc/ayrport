using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.Publishing;

/// <summary>
/// A game that a moderator hid takes no new package, and a package that was already processing when the game was
/// hidden never becomes its active release: otherwise bytes no moderator saw could go live once it is
/// lifted.
/// </summary>
public sealed class HiddenGamePackagesPostgresTests
{
    [PostgresFact]
    public async Task A_package_upload_to_a_hidden_game_is_refused()
    {
        await using var fixture = await Fixture.CreateAsync();
        var game = await fixture.AddGameAsync(hidden: true);

        using var content = new ByteArrayContent(Fixture.Package());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        var response = await fixture.Client.PostAsync(
            $"/api/workspaces/{fixture.WorkspaceId}/games/{game}/uploads", content);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("title-hidden", problem.RootElement.GetProperty("code").GetString());
        Assert.False(await fixture.Db.GameUploads.AnyAsync(u => u.GameId == game));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "uploads")) &&
            Directory.EnumerateFiles(Path.Combine(fixture.Root, "uploads")).Any());
    }

    [PostgresTheory]
    [InlineData(true, "game")]
    [InlineData(false, "game")]
    [InlineData(true, "story")]
    [InlineData(false, "story")]
    public async Task The_local_worker_never_activates_a_release_of_a_hidden_game(bool hidden, string kind)
    {
        await using var fixture = await Fixture.CreateAsync();
        var game = await fixture.AddGameAsync(hidden, kind);
        var upload = await fixture.AddPendingUploadAsync(game, story: kind == PublicationKinds.Story);
        await fixture.ProcessAsync(upload);

        var processed = await fixture.Db.GameUploads.AsNoTracking().SingleAsync(u => u.Id == upload);
        Assert.Equal(GameUploadStatus.Ready, processed.Status);
        var row = await fixture.Db.Games.AsNoTracking().SingleAsync(g => g.Id == game);
        // The release is kept either way; only a game that isn't hidden gets it as its active release.
        var release = await fixture.Db.GameReleases.SingleAsync(r => r.Id == upload && r.IsValidated);
        if (kind == PublicationKinds.Story)
        {
            var story = StoryDeclaration.Read(release.StoryManifestJson);
            Assert.NotNull(story);
            var entry = await fixture.Db.Set<ReleaseGameletRecord>().SingleAsync(r => r.ReleaseId == upload);
            Assert.Equal(Assert.Single(story.Excerpts).AsDeclaration(), entry.Declaration());
        }
        else Assert.Null(release.StoryManifestJson);
        Assert.Equal(hidden ? null : upload, row.ActiveReleaseId);
    }

    [PostgresFact]
    public async Task The_local_worker_refuses_a_story_declaration_before_promoting_a_game_upload()
    {
        await using var fixture = await Fixture.CreateAsync();
        var game = await fixture.AddGameAsync(hidden: false);
        var upload = await fixture.AddPendingUploadAsync(game, story: true);
        await fixture.ProcessAsync(upload);

        var result = await fixture.Db.GameUploads.AsNoTracking().SingleAsync(u => u.Id == upload);
        Assert.Equal(GameUploadStatus.Failed, result.Status);
        Assert.Equal(PackageRejections.InvalidManifest, result.ErrorCode);
        Assert.False(await fixture.Db.GameReleases.AnyAsync(r => r.Id == upload));
        var paths = fixture.Factory.Services.GetRequiredService<StoragePaths>();
        Assert.False(Directory.Exists(paths.Release(upload)));
        Assert.False(Directory.Exists(paths.Staging(upload)));
    }

    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_release_is_activated_by_hand_only_while_the_game_is_not_hidden(bool hidden)
    {
        await using var fixture = await Fixture.CreateAsync();
        var game = await fixture.AddGameAsync(hidden);
        var release = await fixture.AddValidatedReleaseAsync(game);

        var response = await fixture.Client.PutAsJsonAsync(
            $"/api/workspaces/{fixture.WorkspaceId}/games/{game}/active-release", new { releaseId = release });

        var row = await fixture.Db.Games.AsNoTracking().SingleAsync(g => g.Id == game);
        if (hidden)
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("title-hidden", problem.RootElement.GetProperty("code").GetString());
            Assert.Null(row.ActiveReleaseId);
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(release, row.ActiveReleaseId);
        }
    }

    [PostgresTheory]
    [InlineData("game")]
    [InlineData("story")]
    public async Task A_hidden_publication_retains_its_inactive_release(string kind)
    {
        await using var fixture = await Fixture.CreateAsync();
        var game = await fixture.AddGameAsync(hidden: true, kind: kind);
        var release = await fixture.AddValidatedReleaseAsync(game);
        var url = $"/api/workspaces/{fixture.WorkspaceId}/games/{game}/releases/{release}";
        using var response = await fixture.Client.DeleteAsync(url);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("title-hidden", error.GetProperty("code").GetString());
        Assert.True(await fixture.Db.GameReleases.AnyAsync(r => r.Id == release && r.IsValidated));
    }

    private sealed class Fixture : IAsyncDisposable
    {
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
            var root = Path.Combine(Path.GetTempPath(), "ayrport-hidden-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var factory = new AyrportApiFactory(new()
            {
                ["ConnectionStrings:Database"] = connection,
                ["Storage:Mode"] = "local",
                ["Storage:Root"] = root,
                ["Processing:Mode"] = "local",
                ["Processing:ProcessorPath"] = Path.Combine(AppContext.BaseDirectory, "Ayrport.Processor.dll"),
            }, configure: builder => builder.UseTestSubject("hidden-publisher"));
            var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            var workspaceId = factory.Accounts!.Personal("hidden-publisher");
            factory.Accounts!.Publish(workspaceId);
            return new Fixture
            {
                Factory = factory, Client = client, Scope = scope, Db = db, WorkspaceId = workspaceId, Root = root
            };
        }

        public async Task<Guid> AddGameAsync(bool hidden, string kind = PublicationKinds.Game)
        {
            var id = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var story = kind == PublicationKinds.Story ? new StoryMetadata
            {
                Author = "Harbour", Language = "en", Minutes = 3
            } : null;
            Db.Games.Add(new GameRecord
            {
                Kind = kind, Story = story, LiveStory = story,
                Id = id, WorkspaceId = WorkspaceId, Slug = "hidden-" + id.ToString("N"), Title = "Hidden",
                Description = "Test", Audience = GameAudience.Team, IsPublished = false,
                HiddenAt = hidden ? now : null, CreatedAt = now, UpdatedAt = now
            });
            await Db.SaveChangesAsync();
            return id;
        }

        /// <summary>A release processed before it was hidden that isn't the game's active one.</summary>
        public async Task<Guid> AddValidatedReleaseAsync(Guid gameId)
        {
            var id = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            Db.GameReleases.Add(new GameReleaseRecord
            {
                Id = id, GameId = gameId, Sha256 = new string('c', 64), StorageKey = "releases/" + id.ToString("N"),
                IsValidated = true, CreatedAt = now, ValidatedAt = now
            });
            await Db.SaveChangesAsync();
            return id;
        }

        /// <summary>An upload made before it was hidden, waiting for the worker.</summary>
        public async Task<Guid> AddPendingUploadAsync(Guid gameId, bool story)
        {
            var id = Guid.NewGuid();
            var paths = Factory.Services.GetRequiredService<StoragePaths>();
            var package = Package(story);
            Directory.CreateDirectory(Path.GetDirectoryName(paths.Upload(id))!);
            await File.WriteAllBytesAsync(paths.Upload(id), package);
            Db.GameUploads.Add(new GameUploadRecord
            {
                Id = id, GameId = gameId, WorkspaceId = WorkspaceId, CreatedBySubject = "hidden-publisher",
                Status = GameUploadStatus.Pending, ArchiveBytes = package.Length,
                ArchiveSha256 = Convert.ToHexStringLower(SHA256.HashData(package)),
                ArchivePath = Path.GetRelativePath(paths.Root, paths.Upload(id)), CreatedAt = DateTimeOffset.UtcNow
            });
            await Db.SaveChangesAsync();
            return id;
        }

        public async Task ProcessAsync(Guid upload)
        {
            var worker = ActivatorUtilities.CreateInstance<LocalProcessingWorker>(Factory.Services);
            await worker.StartAsync(CancellationToken.None);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                while (await Db.GameUploads.AsNoTracking().AnyAsync(u => u.Id == upload &&
                    (u.Status == GameUploadStatus.Pending || u.Status == GameUploadStatus.Processing), timeout.Token))
                    await Task.Delay(100, timeout.Token);
            }
            finally { await worker.StopAsync(CancellationToken.None); }
        }

        public static byte[] Package(bool story = false)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                Write(zip, "ayrport-game.json", story ? StoryManifestTests.Manifest :
                    "{\"schemaVersion\":2,\"runtime\":\"web\",\"entrypoint\":\"index.html\"}");
                Write(zip, "index.html", "<html>game</html>");
            }
            return stream.ToArray();
        }

        private static void Write(ZipArchive zip, string path, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(path).Open());
            writer.Write(text);
        }

        public async ValueTask DisposeAsync()
        {
            Db.ChangeTracker.Clear();
            await Db.GameUploads.Where(u => u.WorkspaceId == WorkspaceId).ExecuteDeleteAsync();
            await Db.Games.Where(g => g.WorkspaceId == WorkspaceId).ExecuteDeleteAsync();
            Scope.Dispose();
            Client.Dispose();
            await Factory.DisposeAsync();
            Directory.Delete(Root, recursive: true);
        }
    }
}
