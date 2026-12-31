using Ayrport.Api.Storage;
using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Publishing;

public sealed class LocalUploadCleanupTests
{
    [Fact]
    public async Task Reclaims_terminal_uploads_across_pages_but_preserves_live_work_and_releases()
    {
        var root = Path.Combine(Path.GetTempPath(), "ayrport-upload-cleanup-" + Guid.NewGuid().ToString("N"));
        var now = DateTimeOffset.UtcNow;
        var services = new ServiceCollection();
        var databaseName = Guid.NewGuid().ToString();
        services.AddDbContext<AyrportDbContext>(o => o.UseInMemoryDatabase(databaseName));
        await using var provider = services.BuildServiceProvider();
        var paths = new StoragePaths(Options.Create(new StorageOptions { Mode = StorageMode.Local, Root = root }),
            new TestEnvironment());
        var rows = new List<WorkUploadRecord>();
        try
        {
            using (var scope = provider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
                // More than one page, including records whose files have already gone.
                for (var i = 0; i < 105; i++) rows.Add(new() { Id = Guid.NewGuid(),
                    WorkspaceId = "test", CreatedBySubject = "test", ArchiveSha256 = "digest", ArchivePath = "test.zip",
                    Status = i % 2 == 0 ? WorkUploadStatus.Ready : WorkUploadStatus.Failed,
                    CreatedAt = now.AddDays(-3), FinishedAt = now.AddDays(-2) });
                rows.Add(new() { Id = Guid.NewGuid(), Status = WorkUploadStatus.Pending, CreatedAt = now.AddDays(-3),
                    WorkspaceId = "test", CreatedBySubject = "test", ArchiveSha256 = "digest", ArchivePath = "test.zip" });
                rows.Add(new() { Id = Guid.NewGuid(), Status = WorkUploadStatus.Processing, CreatedAt = now.AddDays(-3),
                    WorkspaceId = "test", CreatedBySubject = "test", ArchiveSha256 = "digest", ArchivePath = "test.zip" });
                rows.Add(new() { Id = Guid.NewGuid(), Status = WorkUploadStatus.Failed,
                    WorkspaceId = "test", CreatedBySubject = "test", ArchiveSha256 = "digest", ArchivePath = "test.zip",
                    CreatedAt = now.AddDays(-3), FinishedAt = now.AddHours(-1) });
                db.WorkUploads.AddRange(rows);
                db.WorkReleases.Add(new() { Id = rows[0].Id, WorkId = Guid.NewGuid(),
                    Sha256 = "digest", StorageKey = "retained", IsValidated = true });
                await db.SaveChangesAsync();
            }
            Directory.CreateDirectory(Path.Combine(root, "uploads"));
            foreach (var upload in rows)
            {
                await File.WriteAllTextAsync(paths.Upload(upload.Id), "zip");
                Directory.CreateDirectory(paths.Staging(upload.Id));
                await File.WriteAllTextAsync(Path.Combine(paths.Staging(upload.Id), "partial"), "staging");
                Directory.CreateDirectory(paths.Release(upload.Id));
                await File.WriteAllTextAsync(Path.Combine(paths.Release(upload.Id), "index.html"), "game");
            }
            Directory.CreateDirectory(paths.Parts);
            var abandoned = paths.Part(Guid.NewGuid());
            var recent = paths.Part(Guid.NewGuid());
            await File.WriteAllTextAsync(abandoned, "old part");
            await File.WriteAllTextAsync(recent, "active part");
            File.SetLastWriteTimeUtc(abandoned, now.AddDays(-3).UtcDateTime);
            File.Delete(paths.Upload(rows[2].Id));
            var worker = new LocalUploadCleanupWorker(provider.GetRequiredService<IServiceScopeFactory>(),
                paths, new FixedClock(now), NullLogger<LocalUploadCleanupWorker>.Instance);
            await worker.SweepAsync(CancellationToken.None);
            await worker.SweepAsync(CancellationToken.None); // Cleanup retries are idempotent.
            Assert.False(File.Exists(abandoned));
            Assert.True(File.Exists(recent));
            foreach (var upload in rows.Take(105))
            {
                Assert.False(File.Exists(paths.Upload(upload.Id)));
                Assert.False(Directory.Exists(paths.Staging(upload.Id)));
                Assert.Equal(upload.Id == rows[0].Id, Directory.Exists(paths.Release(upload.Id)));
            }
            foreach (var upload in rows.Skip(105))
            {
                Assert.True(File.Exists(paths.Upload(upload.Id)));
                Assert.True(Directory.Exists(paths.Staging(upload.Id)));
                Assert.True(Directory.Exists(paths.Release(upload.Id)));
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    { public override DateTimeOffset GetUtcNow() => now; }
    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
