using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ayrport.Api.Storage;
using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Ayrport.Processor;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Contracts.Problems;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.Publishing;

/// <summary>
/// The processing worker's package Jobs (<see cref="HostedPackageProcessing"/>) against a stub Kubernetes API and an
/// in-memory store. The chart caps the processor namespace at <c>processor.quota.activeJobs</c> Jobs, finished ones
/// included, so a Job is deleted as soon as its upload's result is recorded, on every path; a transient failure keeps
/// it for the retry. So are the upload's source ZIP and processor output in the upload bucket.
/// </summary>
public sealed class HostedPackageProcessingPostgresTests
{
    [PostgresTheory]
    [InlineData("story", "declared", true)]
    [InlineData("story", "custom", true)]
    [InlineData("story", "gamelets", false)]
    [InlineData("game", "declared", false)]
    public async Task A_release_only_stores_declarations_compatible_with_its_parent(string kind, string build,
        bool accepted)
    {
        await using var fixture = await Fixture.CreateAsync();
        var parent = await fixture.AddGameAsync(kind: kind);
        var files = new List<(string, string)>
        {
            ("index.html", "<html><img src='lantern.svg'></html>"),
            ("lantern.svg", "<svg xmlns='http://www.w3.org/2000/svg'/>")
        };
        if (build == "declared")
            files.Add(("ayrport-game.json", StoryManifestTests.Manifest));
        else if (build == "gamelets")
            files.Add(("ayrport-game.json", """
                {"schemaVersion":2,"runtime":"web","entrypoint":"index.html",
                 "gamelets":[{"slug":"five","title":"Five","objective":"Find five","durationSeconds":15}]}
                """));
        var package = Fixture.Zip(files.ToArray());
        var upload = await fixture.AddUploadAsync(parent, package: package);
        fixture.Kubernetes.State = "succeeded";
        fixture.Storage.Put(fixture.Storage.UploadBucket, GcsGameStorage.OutputKey(upload),
            await Fixture.ProcessorOutputAsync(package));
        await fixture.Processing.ProcessOneAsync(upload, CancellationToken.None);

        var result = await fixture.UploadAsync(upload);
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var release = await db.GameReleases.SingleOrDefaultAsync(r => r.Id == upload);
        var samples = await db.Set<ReleaseGameletRecord>().Where(r => r.ReleaseId == upload).ToListAsync();
        if (!accepted)
        {
            Assert.Equal(GameUploadStatus.Failed, result.Status);
            Assert.Equal(PackageRejections.InvalidManifest, result.ErrorCode);
            Assert.Null(release);
            Assert.Null((await fixture.GameAsync(parent)).ActiveReleaseId);
            Assert.Empty(samples);
            return;
        }
        Assert.Equal(GameUploadStatus.Ready, result.Status);
        Assert.NotNull(release);
        if (build == "custom")
        {
            Assert.Null(release.StoryManifestJson);
            Assert.Empty(samples);
            return;
        }
        var story = StoryDeclaration.Read(release.StoryManifestJson);
        Assert.NotNull(story);
        Assert.Equal(["logbook", "postcard"], story.Routes);
        var sample = Assert.Single(samples);
        Assert.Equal(Assert.Single(story.Excerpts).AsDeclaration(), sample.Declaration());
        Assert.Equal(sample.Declaration().Digest(), sample.Sha256);
        Assert.Equal("postcard", sample.RouteId);
        Assert.Null(sample.AchievementId);
        Assert.False(await db.Gamelets.AnyAsync(slot => slot.GameId == parent)); // Never auto-publish a slot.
    }

    /// <summary>
    /// When the expiry tests' uploads were made: the database is shared, and no other test makes an upload this old,
    /// so their expiry touches only these.
    /// </summary>
    private static readonly DateTimeOffset LongAgo = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task A_missing_job_is_created_with_a_short_ttl_and_a_running_one_is_left_alone()
    {
        await using var fixture = await Fixture.CreateAsync();
        var upload = await fixture.AddUploadAsync(await fixture.AddGameAsync());

        await fixture.Processing.ProcessOneAsync(upload, CancellationToken.None);
        var create = Assert.Single(fixture.Kubernetes.Requests, r => r.Method == "POST");
        Assert.Equal("/apis/batch/v1/namespaces/ayrport-process/jobs", create.Path);
        using (var job = JsonDocument.Parse(create.Body!))
        {
            Assert.Equal(ProcessorJobs.Name(upload), job.RootElement.GetProperty("metadata").GetProperty("name").GetString());
            Assert.Equal("gvisor", job.RootElement.GetProperty("spec").GetProperty("template")
                .GetProperty("spec").GetProperty("runtimeClassName").GetString());
            Assert.Equal(300, job.RootElement.GetProperty("spec").GetProperty("ttlSecondsAfterFinished").GetInt32());
        }

        fixture.Kubernetes.State = "running";
        await fixture.Processing.ProcessOneAsync(upload, CancellationToken.None);
        Assert.DoesNotContain(fixture.Kubernetes.Requests, r => r.Method == "DELETE");
        Assert.Equal(GameUploadStatus.Processing, (await fixture.UploadAsync(upload)).Status);
    }

    /// <summary>However long an upload waits for a place, it is processed when one is free.</summary>
    [PostgresFact]
    public async Task An_upload_waits_while_every_job_place_is_taken()
    {
        await using var fixture = await Fixture.CreateAsync();
        var upload = await fixture.AddUploadAsync(await fixture.AddGameAsync());
        var track = await fixture.AddTrackUploadAsync();
        fixture.Kubernetes.QuotaIsFull = true;

        await fixture.Processing.ProcessOneAsync(upload, CancellationToken.None);
        await fixture.Tracks.ProcessAsync(track, CancellationToken.None);
        // Waiting isn't processing time, which has a limit.
        var package = await fixture.UploadAsync(upload);
        Assert.Equal((GameUploadStatus.Pending, null), (package.Status, package.StartedAt));
        var waiting = await fixture.TrackUploadAsync(track);
        Assert.Equal(("Pending", null), (waiting.Status, waiting.StartedAt));

        fixture.Kubernetes.QuotaIsFull = false;
        await fixture.Processing.ProcessOneAsync(upload, CancellationToken.None);
        await fixture.Tracks.ProcessAsync(track, CancellationToken.None);
        Assert.Equal(GameUploadStatus.Processing, (await fixture.UploadAsync(upload)).Status);
        Assert.Equal("Processing", (await fixture.TrackUploadAsync(track)).Status);
    }

    [PostgresFact]
    public async Task An_upload_that_still_fails_after_an_hour_ends_as_failed()
    {
        await using var fixture = await Fixture.CreateAsync();
        var upload = await fixture.AddUploadAsync(await fixture.AddGameAsync());
        fixture.Kubernetes.State = "succeeded";
        fixture.Storage.Put(fixture.Storage.UploadBucket, GcsGameStorage.OutputKey(upload),
            await Fixture.ProcessorOutputAsync());
        fixture.Storage.BeforeReleaseUpload = () => throw new IOException("This object can never be stored.");
        await Assert.ThrowsAnyAsync<IOException>(() => fixture.Processing.ProcessOneAsync(upload, CancellationToken.None));
        Assert.Equal(GameUploadStatus.Processing, (await fixture.UploadAsync(upload)).Status);

        using (var scope = fixture.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().GameUploads.Where(u => u.Id == upload)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.StartedAt,
                    DateTimeOffset.UtcNow - HostedPackageProcessing.MaxProcessingTime - TimeSpan.FromMinutes(1)));
        await fixture.Processing.ProcessOneAsync(upload, CancellationToken.None);

        var recorded = await fixture.UploadAsync(upload);
        Assert.Equal((GameUploadStatus.Failed, PackageRejections.ProcessingFailed), (recorded.Status, recorded.ErrorCode));
        Assert.False(recorded.ReleaseCopiesPending);
        Assert.Single(fixture.Kubernetes.Requests, r => r.Method == "DELETE");
        Assert.DoesNotContain(fixture.Storage.Keys, key => key.Contains(upload.ToString("N")));
    }

    public static TheoryData<string> Outcomes => new()
    {
        "ready", "failed-job", "invalid-package", "retained-quota-exceeded", "hidden-game",
        PackageRejections.MissingIndex, "unknown-rejection"
    };

    [PostgresTheory]
    [MemberData(nameof(Outcomes))]
    public async Task The_job_is_deleted_once_the_uploads_result_is_recorded(string outcome)
    {
        await using var fixture = await Fixture.CreateAsync(outcome == "retained-quota-exceeded"
            ? new() { ["retained_bytes_mb"] = 0 } : null);
        var game = await fixture.AddGameAsync(hidden: outcome == "hidden-game");
        var upload = await fixture.AddUploadAsync(game);
        fixture.Kubernetes.State = outcome == "failed-job" ? "failed" : "succeeded";
        if (outcome == "invalid-package")
            fixture.Storage.Put(fixture.Storage.UploadBucket, GcsGameStorage.OutputKey(upload), "not a tar"u8.ToArray());
        else if (outcome == PackageRejections.MissingIndex)
            // The processor's own answer for a ZIP without index.html: its rejection alone.
            fixture.Storage.Put(fixture.Storage.UploadBucket, GcsGameStorage.OutputKey(upload),
                await Fixture.ProcessorOutputAsync(Fixture.Zip(("readme.txt", "no game"))));
        else if (outcome == "unknown-rejection")
            // A processor can only fail its own upload, and only with a code the studio knows.
            fixture.Storage.Put(fixture.Storage.UploadBucket, GcsGameStorage.OutputKey(upload),
                Fixture.Tar((PackageRejection.FileName, "{\"code\":\"Call +1 555 0100 to unlock your game\"}")));
        else
            fixture.Storage.Put(fixture.Storage.UploadBucket, GcsGameStorage.OutputKey(upload),
                await Fixture.ProcessorOutputAsync());

        await fixture.Processing.ProcessOneAsync(upload, CancellationToken.None);

        var delete = Assert.Single(fixture.Kubernetes.Requests, r => r.Method == "DELETE");
        Assert.Equal($"/apis/batch/v1/namespaces/ayrport-process/jobs/{ProcessorJobs.Name(upload)}" +
            "?propagationPolicy=Background", delete.Path);
        // Whatever the result, the source ZIP and the processor output leave the upload bucket.
        Assert.DoesNotContain(fixture.Storage.Keys, key => key.StartsWith($"uploads/uploads/{upload:N}/"));
        var recorded = await fixture.UploadAsync(upload);
        Assert.NotNull(recorded.ArtifactsDeletedAt);
        var active = (await fixture.GameAsync(game)).ActiveReleaseId;
        switch (outcome)
        {
            case "ready":
                Assert.Equal((GameUploadStatus.Ready, (Guid?)upload), (recorded.Status, active));
                // The release takes the label given with the upload.
                Assert.Equal("1.0", (await fixture.ReleaseVersionAsync(upload)));
                Assert.Contains(fixture.Storage.Keys, key => key.EndsWith($"releases/{upload:N}/index.html"));
                // The script's Brotli copy sits beside the release, and its row says how big it is.
                Assert.Equal([$"{fixture.Storage.ReleaseBucket}/encoded/{upload:N}/br/game.js"],
                    fixture.Storage.Keys.Where(key => key.Contains("/encoded/")).ToArray());
                using (var scope = fixture.Services.CreateScope())
                {
                    var files = await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().ReleaseFiles
                        .AsNoTracking().Where(f => f.ReleaseId == upload).ToDictionaryAsync(f => f.Path);
                    var declaration = await scope.ServiceProvider.GetRequiredService<AyrportDbContext>()
                        .Set<ReleaseGameletRecord>().AsNoTracking().SingleAsync(d => d.ReleaseId == upload);
                    Assert.Equal("five", declaration.Slug);
                    Assert.Equal(declaration.Declaration().Digest(), declaration.Sha256);
                    Assert.Null(files["index.html"].BrotliBytes);
                    Assert.Null(files["cover.png"].BrotliBytes);
                    Assert.InRange(files["game.js"].BrotliBytes!.Value, 1, files["game.js"].Bytes / 10);
                    Assert.Equal(files["game.js"].BrotliBytes,
                        fixture.Storage.Get(fixture.Storage.ReleaseBucket,
                            $"encoded/{upload:N}/br/game.js").Length);
                }
                break;
            case "hidden-game":
                // Kept as a release, but a hidden game never gets new bytes activated.
                Assert.Equal((GameUploadStatus.Ready, (Guid?)null), (recorded.Status, active));
                break;
            default:
                Assert.Equal((GameUploadStatus.Failed, outcome switch
                    {
                        "failed-job" => "processing-failed",
                        "unknown-rejection" => PackageRejections.InvalidPackage,
                        _ => outcome
                    }), (recorded.Status, recorded.ErrorCode));
                Assert.Null(active);
                break;
        }
    }

    [PostgresFact]
    public async Task A_transient_failure_keeps_the_job_so_its_output_is_collected_on_the_next_pass()
    {
        await using var fixture = await Fixture.CreateAsync();
        var game = await fixture.AddGameAsync();
        var upload = await fixture.AddUploadAsync(game);
        fixture.Kubernetes.State = "succeeded";
        fixture.Storage.Put(fixture.Storage.UploadBucket, GcsGameStorage.OutputKey(upload),
            await Fixture.ProcessorOutputAsync());
        fixture.Entitlements.Unavailable = true;

        await Assert.ThrowsAsync<AccountsUnavailableException>(() =>
            fixture.Processing.ProcessOneAsync(upload, CancellationToken.None));
        Assert.DoesNotContain(fixture.Kubernetes.Requests, r => r.Method == "DELETE");
        Assert.Equal(GameUploadStatus.Processing, (await fixture.UploadAsync(upload)).Status);
        Assert.Contains(fixture.Storage.UploadBucket + "/" + GcsGameStorage.SourceKey(upload), fixture.Storage.Keys);
        Assert.Contains(fixture.Storage.UploadBucket + "/" + GcsGameStorage.OutputKey(upload), fixture.Storage.Keys);

        fixture.Entitlements.Unavailable = false;
        await fixture.Processing.ProcessOneAsync(upload, CancellationToken.None);
        Assert.Equal(GameUploadStatus.Ready, (await fixture.UploadAsync(upload)).Status);
        Assert.Single(fixture.Kubernetes.Requests, r => r.Method == "DELETE");
        Assert.DoesNotContain(fixture.Storage.Keys, key => key.StartsWith($"uploads/uploads/{upload:N}/"));
    }

    [PostgresFact]
    public async Task The_sweep_removes_what_a_failed_delete_and_older_uploads_left_in_the_bucket()
    {
        await using var fixture = await Fixture.CreateAsync();
        var game = await fixture.AddGameAsync();
        var leftover = await fixture.AddUploadAsync(game);
        var recent = await fixture.AddUploadAsync(game);
        var waiting = await fixture.AddUploadAsync(game);
        fixture.Storage.Put(fixture.Storage.UploadBucket, GcsGameStorage.OutputKey(leftover), [1]);
        await fixture.FinishAsync(leftover, DateTimeOffset.UtcNow.AddHours(-1));
        await fixture.FinishAsync(recent, DateTimeOffset.UtcNow);

        // A storage outage: nothing is recorded as removed, so the next sweep tries again.
        fixture.Storage.FailDeletes = true;
        Assert.Equal(0, await fixture.Processing.SweepArtifactsAsync(CancellationToken.None));
        Assert.Null((await fixture.UploadAsync(leftover)).ArtifactsDeletedAt);

        // (The database is shared with other tests, so this checks these uploads rather than the sweep's count.)
        fixture.Storage.FailDeletes = false;
        Assert.True(await fixture.Processing.SweepArtifactsAsync(CancellationToken.None) >= 1);
        Assert.DoesNotContain(fixture.Storage.Keys, key => key.StartsWith($"uploads/uploads/{leftover:N}/"));
        Assert.NotNull((await fixture.UploadAsync(leftover)).ArtifactsDeletedAt);
        // A result recorded moments ago, and an upload still waiting, keep theirs.
        Assert.Contains(fixture.Storage.UploadBucket + "/" + GcsGameStorage.SourceKey(recent), fixture.Storage.Keys);
        Assert.Contains(fixture.Storage.UploadBucket + "/" + GcsGameStorage.SourceKey(waiting), fixture.Storage.Keys);
        Assert.Null((await fixture.UploadAsync(recent)).ArtifactsDeletedAt);
    }

    [PostgresFact]
    public async Task An_upload_the_retention_policy_expires_while_it_is_committed_stays_expired()
    {
        await using var fixture = await Fixture.CreateAsync();
        var game = await fixture.AddGameAsync();
        var upload = await fixture.AddUploadAsync(game, LongAgo);
        fixture.Kubernetes.State = "succeeded";
        fixture.Storage.Put(fixture.Storage.UploadBucket, GcsGameStorage.OutputKey(upload),
            await Fixture.ProcessorOutputAsync());
        // The processor picked this up before stalling. A fresh attempt would
        // not qualify for orphan expiry even if the upload itself was old.
        using (var setup = fixture.Services.CreateScope())
            await setup.ServiceProvider.GetRequiredService<AyrportDbContext>().GameUploads.Where(u => u.Id == upload)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, GameUploadStatus.Processing)
                    .SetProperty(x => x.StartedAt, LongAgo));
        // A retention pass expires the upload while the worker copies its files, after the worker read it.
        var expired = new List<Guid>();
        fixture.Storage.BeforeReleaseUpload = async () =>
        {
            if (expired.Count > 0) return;
            using var scope = fixture.Services.CreateScope();
            expired.AddRange(await new RetentionRepository(scope.ServiceProvider.GetRequiredService<AyrportDbContext>())
                .ExpireUploadsAsync(LongAgo.AddDays(1), DateTimeOffset.UtcNow, CancellationToken.None));
        };

        await fixture.Processing.ProcessOneAsync(upload, CancellationToken.None);

        Assert.Contains(upload, expired);
        var recorded = await fixture.UploadAsync(upload);
        Assert.Equal((GameUploadStatus.Failed, "upload-expired", (Guid?)null),
            (recorded.Status, recorded.ErrorCode, recorded.ReleaseId));
        using (var scope = fixture.Services.CreateScope())
            Assert.False(await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().GameReleases
                .AnyAsync(r => r.Id == upload));
        Assert.Null((await fixture.GameAsync(game)).ActiveReleaseId);
        // The copied files belong to no release; the Job and the upload's objects go as for any recorded result.
        Assert.DoesNotContain(fixture.Storage.Keys, key => key.StartsWith($"releases/releases/{upload:N}/"));
        Assert.DoesNotContain(fixture.Storage.Keys, key => key.StartsWith($"releases/encoded/{upload:N}/"));
        Assert.Single(fixture.Kubernetes.Requests, r => r.Method == "DELETE");
        Assert.DoesNotContain(fixture.Storage.Keys, key => key.StartsWith($"uploads/uploads/{upload:N}/"));
    }

    [PostgresFact]
    public async Task Interrupted_release_copies_are_reclaimed_only_after_failure_and_cleanup_retries()
    {
        await using var fixture = await Fixture.CreateAsync();
        var game = await fixture.AddGameAsync();
        var upload = await fixture.AddUploadAsync(game);
        fixture.Kubernetes.State = "succeeded";
        fixture.Storage.Put(fixture.Storage.UploadBucket, GcsGameStorage.OutputKey(upload),
            await Fixture.ProcessorOutputAsync());
        fixture.Storage.BeforeReleaseUpload = () => throw new IOException("interrupted");
        await Assert.ThrowsAnyAsync<IOException>(() => fixture.Processing.ProcessOneAsync(upload, CancellationToken.None));
        Assert.True((await fixture.UploadAsync(upload)).ReleaseCopiesPending);
        var first = GcsGameStorage.ReleaseKey(upload, "game.js");
        var encoded = ReleaseEncodings.ObjectKey(upload, "game.js");
        var other = GcsGameStorage.ReleaseKey(Guid.NewGuid(), "game.js");
        foreach (var key in new[] { first, encoded, other })
            fixture.Storage.Put(fixture.Storage.ReleaseBucket, key, [42]);

        await fixture.Processing.SweepArtifactsAsync(CancellationToken.None);
        Assert.True((await fixture.UploadAsync(upload)).ReleaseCopiesPending);
        Assert.Contains("releases/" + first, fixture.Storage.Keys);
        using (var scope = fixture.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().GameUploads.Where(u => u.Id == upload)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, GameUploadStatus.Failed)
                    .SetProperty(u => u.FinishedAt, LongAgo).SetProperty(u => u.ArtifactsDeletedAt, LongAgo));

        fixture.Storage.FailDeletes = true;
        await fixture.Processing.SweepArtifactsAsync(CancellationToken.None);
        Assert.True((await fixture.UploadAsync(upload)).ReleaseCopiesPending);
        fixture.Storage.FailDeletes = false;
        await fixture.Processing.SweepArtifactsAsync(CancellationToken.None);
        await fixture.Processing.SweepArtifactsAsync(CancellationToken.None);
        Assert.False((await fixture.UploadAsync(upload)).ReleaseCopiesPending);
        Assert.DoesNotContain("releases/" + first, fixture.Storage.Keys);
        Assert.DoesNotContain("releases/" + encoded, fixture.Storage.Keys);
        Assert.Contains("releases/" + other, fixture.Storage.Keys);
    }

    [PostgresFact]
    public async Task An_upload_committed_first_is_left_alone_by_the_expiry()
    {
        await using var fixture = await Fixture.CreateAsync();
        var game = await fixture.AddGameAsync();
        var upload = await fixture.AddUploadAsync(game, LongAgo);
        fixture.Kubernetes.State = "succeeded";
        fixture.Storage.Put(fixture.Storage.UploadBucket, GcsGameStorage.OutputKey(upload),
            await Fixture.ProcessorOutputAsync());
        await fixture.Processing.ProcessOneAsync(upload, CancellationToken.None);

        using var scope = fixture.Services.CreateScope();
        var expired = await new RetentionRepository(scope.ServiceProvider.GetRequiredService<AyrportDbContext>())
            .ExpireUploadsAsync(LongAgo.AddDays(1), DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.DoesNotContain(upload, expired);
        Assert.Equal(GameUploadStatus.Ready, (await fixture.UploadAsync(upload)).Status);
        Assert.Equal((Guid?)upload, (await fixture.GameAsync(game)).ActiveReleaseId);
    }

    [PostgresFact]
    public async Task A_failed_delete_is_left_to_the_ttl_and_never_undoes_the_recorded_result()
    {
        await using var fixture = await Fixture.CreateAsync();
        var upload = await fixture.AddUploadAsync(await fixture.AddGameAsync());
        fixture.Kubernetes.State = "failed";
        fixture.Kubernetes.DeleteStatus = HttpStatusCode.InternalServerError;

        await fixture.Processing.ProcessOneAsync(upload, CancellationToken.None);

        Assert.Single(fixture.Kubernetes.Requests, r => r.Method == "DELETE");
        Assert.Equal(GameUploadStatus.Failed, (await fixture.UploadAsync(upload)).Status);
    }

    /// <summary>One workspace's hundred uploads don't make everybody else wait for all of them, whatever they are.</summary>
    [PostgresFact]
    public async Task Workspaces_take_turns_for_the_places()
    {
        await using var temporary = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        await using var flood = await Fixture.CreateAsync(connection: temporary.ConnectionString);
        await using var other = await Fixture.CreateAsync(connection: temporary.ConnectionString);
        var at = DateTimeOffset.UtcNow.AddHours(-2);
        var (title, track) = (await flood.AddGameAsync(), await flood.AddGameAsync(kind: PublicationKinds.Track));
        List<Guid> pictures = [], recordings = [];
        for (var n = 0; n < 40; n++)
        {
            pictures.Add(await flood.AddMediaUploadAsync(title, at.AddSeconds(n)));
            recordings.Add(await flood.AddTrackUploadAsync(track, at.AddMinutes(1).AddSeconds(n)));
        }
        var build = await flood.AddUploadAsync(title, at.AddMinutes(30));
        var theirs = await other.AddMediaUploadAsync(await other.AddGameAsync(), at.AddHours(1));
        var last = await other.AddTrackUploadAsync(at: at.AddHours(1).AddSeconds(1));

        async Task<IReadOnlyList<ProcessingTurn>> NextAsync(bool tracks = true)
        {
            using var scope = flood.Services.CreateScope();
            return await ProcessingTurns.NextAsync(scope.ServiceProvider.GetRequiredService<AyrportDbContext>(), tracks, 25, default);
        }
        var turns = await NextAsync();
        Assert.Equal(25, turns.Count);
        Assert.Equal([new(ProcessingKind.Package, build, false), new(ProcessingKind.Media, theirs, false),
            new(ProcessingKind.Media, pictures[0], false), new(ProcessingKind.Track, last, false),
            new(ProcessingKind.Media, pictures[1], false)], turns.Take(5));
        Assert.DoesNotContain(await NextAsync(tracks: false), t => t.Kind == ProcessingKind.Track);

        // What was started is always there, however many wait, and is a turn of its workspace already.
        await flood.Media.ProcessOneAsync(pictures[39], default);
        await flood.Tracks.ProcessAsync(recordings[39], default);
        turns = await NextAsync();
        Assert.Equal(27, turns.Count);
        Assert.Equal([new(ProcessingKind.Media, pictures[39], true), new(ProcessingKind.Track, recordings[39], true),
            new(ProcessingKind.Media, theirs, false), new(ProcessingKind.Track, last, false),
            new(ProcessingKind.Package, build, false)], turns.Take(5));
    }

    /// <summary>A finished Job holds its place until it is collected, so that comes first.</summary>
    [PostgresFact]
    public async Task Every_upload_gets_a_place_although_there_are_two()
    {
        await using var temporary = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        await using var fixture = await Fixture.CreateAsync(connection: temporary.ConnectionString);
        var (title, track) = (await fixture.AddGameAsync(), await fixture.AddGameAsync(kind: PublicationKinds.Track));
        for (var n = 0; n < 30; n++) await fixture.AddMediaUploadAsync(title, DateTimeOffset.UtcNow.AddHours(-1).AddSeconds(n));
        await fixture.AddTrackUploadAsync(track);
        var build = await fixture.AddUploadAsync(title);
        fixture.Kubernetes.Places = 2;
        using var worker = ActivatorUtilities.CreateInstance<HostedProcessingWorker>(fixture.Services, fixture.Processing, fixture.Media,
            fixture.Tracks, TimeProvider.System, NullLogger<HostedProcessingWorker>.Instance);

        await worker.PassAsync(default);
        Assert.Equal(GameUploadStatus.Processing, (await fixture.UploadAsync(build)).Status);
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        Assert.Equal(1, await db.GameMedia.CountAsync(m => m.Status == GameMediaStatus.Processing));
        Assert.Equal(29, await db.GameMedia.CountAsync(m => m.Status == GameMediaStatus.Pending && m.StartedAt == null));
        // One Job more than there are places is asked for, not one for each that waits.
        Assert.Equal(3, fixture.Kubernetes.Requests.Count(r => r.Method == "POST"));

        // 32 uploads, two at a time.
        for (var pass = 1; pass <= 16; pass++) await worker.PassAsync(default);
        Assert.Equal(30, await db.GameMedia.CountAsync(m => m.Status == GameMediaStatus.Failed));
        Assert.Equal(1, await db.AudioAssets.CountAsync(a => a.Status == "Failed"));
        Assert.Equal(GameUploadStatus.Failed, (await fixture.UploadAsync(build)).Status);
    }

    /// <summary>One person who chooses a cover again and again would otherwise fill every place.</summary>
    [PostgresFact]
    public async Task A_picture_that_is_replaced_while_it_is_processed_gives_its_place_back()
    {
        await using var temporary = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        await using var fixture = await Fixture.CreateAsync(connection: temporary.ConnectionString);
        var title = await fixture.AddGameAsync();
        fixture.Kubernetes.Places = 1;
        using var worker = ActivatorUtilities.CreateInstance<HostedProcessingWorker>(fixture.Services, fixture.Processing, fixture.Media,
            fixture.Tracks, TimeProvider.System, NullLogger<HostedProcessingWorker>.Instance);
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var pipeline = new GameMediaPipeline(db);
        var first = await fixture.AddMediaUploadAsync(title, DateTimeOffset.UtcNow);
        await worker.PassAsync(default);

        var now = DateTimeOffset.UtcNow;
        await db.GameMedia.Where(m => m.Id == first).ExecuteUpdateAsync(set => set.SetProperty(m => m.DeletedAt, now));
        var next = await fixture.AddMediaUploadAsync(title, now);
        // Its files stay for as long as its Job may still run.
        Assert.Empty(await pipeline.ListTombstonesAsync(20, now, default));
        Assert.Equal([first], await pipeline.ListTombstonesAsync(20, now.AddMinutes(16), default));

        await worker.PassAsync(default);
        Assert.EndsWith(ProcessorJobs.MediaName(first), Assert.Single(fixture.Kubernetes.Requests, r => r.Method == "DELETE").Path.Split('?')[0]);
        Assert.Equal(GameMediaStatus.Processing, await db.GameMedia.Where(m => m.Id == next).Select(m => m.Status).SingleAsync());
        Assert.Equal([first], await pipeline.ListTombstonesAsync(20, now, default));
    }

    [PostgresFact]
    public async Task A_picture_that_keeps_failing_ends_as_failed()
    {
        await using var fixture = await Fixture.CreateAsync();
        var picture = await fixture.AddMediaUploadAsync(await fixture.AddGameAsync(), DateTimeOffset.UtcNow);
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        // Its Job says that it succeeded, and there is no output.
        fixture.Kubernetes.State = "succeeded";
        await Assert.ThrowsAsync<IOException>(() => fixture.Media.ProcessOneAsync(picture, default));
        Assert.Equal(GameMediaStatus.Processing, (await db.GameMedia.AsNoTracking().SingleAsync(m => m.Id == picture)).Status);

        await db.GameMedia.Where(m => m.Id == picture).ExecuteUpdateAsync(set => set.SetProperty(m => m.StartedAt,
            DateTimeOffset.UtcNow - HostedPackageProcessing.MaxProcessingTime - TimeSpan.FromMinutes(1)));
        Assert.True(await fixture.Media.ProcessOneAsync(picture, default));
        Assert.Equal(GameMediaStatus.Failed, (await db.GameMedia.AsNoTracking().SingleAsync(m => m.Id == picture)).Status);
        Assert.Single(fixture.Kubernetes.Requests, r => r.Method == "DELETE");
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private const string Publisher = "hosted-publisher";
        public required ServiceProvider Services { get; init; }
        public required HostedPackageProcessing Processing { get; init; }
        public required HostedMediaProcessing Media { get; init; }
        public required AudioProcessing Tracks { get; init; }
        public required KubernetesApi Kubernetes { get; init; }
        public required MemoryStorage Storage { get; init; }
        public required SwitchableEntitlements Entitlements { get; init; }
        public required string WorkspaceId { get; init; }

        public static async Task<Fixture> CreateAsync(Dictionary<string, int?>? limits = null, string? connection = null)
        {
            connection ??= PostgresFactAttribute.ServerConnectionString;
            var accounts = new TestAccounts();
            var entitlements = new SwitchableEntitlements(accounts);
            var kubernetes = new KubernetesApi();
            var storage = new MemoryStorage();
            var processing = new ProcessingOptions
            {
                Namespace = "ayrport-process", RuntimeClassName = "gvisor", InstanceName = "t", JobServiceAccount = "ayrport-processor",
                Image = "registry.example/processor@sha256:" + new string('0', 64), WorkerEnabled = true
            };
            var jobs = new ProcessorJobs(processing, kubernetes, new Uri("https://kubernetes.test"),
                _ => Task.FromResult("worker-token"), NullLogger.Instance);
            var services = new ServiceCollection()
                .AddDbContext<AyrportDbContext>(o => o.UseNpgsql(connection))
                .AddSingleton<IWorkspaceMemberships>(accounts)
                .AddSingleton<IWorkspaceEntitlements>(entitlements)
                .AddSingleton<IProcessingStorage>(storage)
                .AddSingleton(jobs);
            var provider = services.BuildServiceProvider();
            var workspaceId = accounts.Personal(Publisher);
            accounts.Publish(workspaceId, limits: limits);
            using (var scope = provider.CreateScope())
                await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().Database.MigrateAsync();
            return new Fixture
            {
                Services = provider, Kubernetes = kubernetes, Storage = storage, Entitlements = entitlements,
                WorkspaceId = workspaceId,
                Processing = new HostedPackageProcessing(provider.GetRequiredService<IServiceScopeFactory>(), jobs,
                    storage, TimeProvider.System, NullLogger<HostedPackageProcessing>.Instance),
                Media = new HostedMediaProcessing(provider.GetRequiredService<IServiceScopeFactory>(), jobs,
                    storage, TimeProvider.System, NullLogger<HostedMediaProcessing>.Instance),
                Tracks = new AudioProcessing(provider.GetRequiredService<IServiceScopeFactory>(),
                    new AudioStorage(provider, Options.Create(new StorageOptions { Mode = StorageMode.Gcs }),
                        Options.Create(processing)),
                    Options.Create(processing), new TestHostEnvironment(), TimeProvider.System,
                    NullLogger<AudioProcessing>.Instance)
            };
        }

        public async Task<Guid> AddGameAsync(bool hidden = false, string kind = PublicationKinds.Game)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            var id = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var story = kind == PublicationKinds.Story ? new StoryMetadata
            {
                Author = "Harbour", Language = "en", Minutes = 3
            } : null;
            db.Games.Add(new GameRecord
            {
                Kind = kind, Story = story, LiveStory = story,
                Id = id, WorkspaceId = WorkspaceId, Slug = "hosted-" + id.ToString("N"), Title = "Hosted",
                Description = "Test", Audience = GameAudience.Team, HiddenAt = hidden ? now : null,
                CreatedAt = now, UpdatedAt = now
            });
            await db.SaveChangesAsync();
            return id;
        }

        public async Task<Guid> AddUploadAsync(Guid gameId, DateTimeOffset? createdAt = null, string? version = "1.0",
            byte[]? package = null)
        {
            package ??= Package;
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            var id = Guid.NewGuid();
            db.GameUploads.Add(new GameUploadRecord
            {
                Id = id, GameId = gameId, WorkspaceId = WorkspaceId, CreatedBySubject = Publisher,
                Status = GameUploadStatus.Pending, ArchiveBytes = package.Length,
                ArchiveSha256 = Convert.ToHexStringLower(SHA256.HashData(package)),
                ArchivePath = GcsGameStorage.SourceKey(id), CreatedAt = createdAt ?? DateTimeOffset.UtcNow,
                Version = version
            });
            await db.SaveChangesAsync();
            // As the API stores it.
            Storage.Put(Storage.UploadBucket, GcsGameStorage.SourceKey(id), package);
            return id;
        }

        public async Task<Guid> AddMediaUploadAsync(Guid gameId, DateTimeOffset at)
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            var media = new GameMediaRecord
            {
                Id = Guid.NewGuid(), GameId = gameId, Kind = GameMediaKind.Screenshot, AltText = "",
                Status = GameMediaStatus.Pending, SourceSha256 = new string('a', 64), CreatedBySubject = Publisher, CreatedAt = at
            };
            db.GameMedia.Add(media);
            await db.SaveChangesAsync();
            return media.Id;
        }

        public async Task<Guid> AddTrackUploadAsync(Guid? title = null, DateTimeOffset? at = null)
        {
            var gameId = title ?? await AddGameAsync(kind: PublicationKinds.Track);
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            var track = new AudioAsset
            {
                Id = Guid.NewGuid(), GameId = gameId, Format = "wav", CreatedAt = at ?? DateTimeOffset.UtcNow
            };
            db.AudioAssets.Add(track);
            await db.SaveChangesAsync();
            return track.Id;
        }

        public async Task<AudioAsset> TrackUploadAsync(Guid id)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().AudioAssets.AsNoTracking()
                .SingleAsync(a => a.Id == id);
        }

        public async Task<string?> ReleaseVersionAsync(Guid releaseId)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().GameReleases.AsNoTracking()
                .Where(r => r.Id == releaseId).Select(r => r.Version).SingleAsync();
        }

        /// <summary>Records an upload's result as of <paramref name="at"/>, leaving its bucket objects.</summary>
        public async Task FinishAsync(Guid id, DateTimeOffset at)
        {
            using var scope = Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().GameUploads.Where(u => u.Id == id)
                .ExecuteUpdateAsync(set => set.SetProperty(u => u.Status, GameUploadStatus.Ready)
                    .SetProperty(u => u.FinishedAt, at));
        }

        public async Task<GameUploadRecord> UploadAsync(Guid id)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().GameUploads.AsNoTracking()
                .SingleAsync(u => u.Id == id);
        }

        public async Task<GameRecord> GameAsync(Guid id)
        {
            using var scope = Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().Games.AsNoTracking()
                .SingleAsync(g => g.Id == id);
        }

        private static readonly byte[] Package = Zip(
            ("ayrport-game.json", """
                {"schemaVersion":2,"runtime":"web","entrypoint":"index.html",
                 "gamelets":[{"slug":"five","title":"Five","objective":"Find five","durationSeconds":15}]}
                """),
            ("index.html", "<html>hosted</html>"),
            // Worth a Brotli copy; the image, and the page (too small), aren't.
            ("game.js", string.Concat(Enumerable.Repeat("player.update(dt); ", 400))),
            ("cover.png", string.Concat(Enumerable.Repeat("not really a png ", 200))));

        public static byte[] Zip(params (string Path, string Text)[] files)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var (path, text) in files)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(path).Open());
                    writer.Write(text);
                }
            return stream.ToArray();
        }

        /// <summary>A flat TAR of these files, as a processor (a compromised one, in a test) could write it.</summary>
        public static byte[] Tar(params (string Name, string Text)[] files)
        {
            using var stream = new MemoryStream();
            using (var writer = new System.Formats.Tar.TarWriter(stream, leaveOpen: true))
                foreach (var (name, text) in files)
                    writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, name)
                    {
                        DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text))
                    });
            return stream.ToArray();
        }

        /// <summary>
        /// The flat TAR the processor Job writes for <paramref name="package"/> (by default <see cref="Package"/>),
        /// made by the processor itself.
        /// </summary>
        public static async Task<byte[]> ProcessorOutputAsync(byte[]? package = null)
        {
            byte[]? output = null;
            using var transport = new Transport(async (request, ct) =>
            {
                if (request.Method == HttpMethod.Get)
                    return new HttpResponseMessage(HttpStatusCode.OK)
                        { Content = new ByteArrayContent(package ?? Package) };
                output = await request.Content!.ReadAsByteArrayAsync(ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });
            const string signed = "https://storage.googleapis.com/ayrport-test/object?X-Goog-Signature=abc";
            await RemotePackageProcessor.ProcessAsync(signed, signed, CancellationToken.None, transport);
            return output!;
        }

        public async ValueTask DisposeAsync()
        {
            using (var scope = Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
                await db.GameUploads.Where(u => u.WorkspaceId == WorkspaceId).ExecuteDeleteAsync();
                await db.GameMedia.Where(m => db.Games.Any(g => g.Id == m.GameId && g.WorkspaceId == WorkspaceId)).ExecuteDeleteAsync();
                await db.Games.Where(g => g.WorkspaceId == WorkspaceId).ExecuteDeleteAsync();
            }
            await Services.DisposeAsync();
        }
    }

    private sealed record KubernetesRequest(string Method, string Path, string? Authorization, string? Body);

    /// <summary>
    /// The batch/v1 Jobs routes the worker calls, answering one Job in <see cref="State"/>. With <see cref="Places"/> it keeps
    /// the Jobs that it was asked for, up to so many, and each fails at once.
    /// </summary>
    private sealed class KubernetesApi : HttpMessageHandler
    {
        public ConcurrentQueue<KubernetesRequest> Requests { get; } = new();
        public string State { get; set; } = "missing";
        public HttpStatusCode DeleteStatus { get; set; } = HttpStatusCode.OK;
        public bool QuotaIsFull { get; set; }
        public int? Places { get; set; }
        private readonly HashSet<string> held = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Enqueue(new(request.Method.Method, request.RequestUri!.PathAndQuery,
                request.Headers.Authorization?.ToString(),
                request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
            Assert.Equal("Bearer worker-token", request.Headers.Authorization?.ToString());
            if (Places is { } places)
            {
                var job = request.RequestUri.Segments[^1];
                if (request.Method == HttpMethod.Post)
                {
                    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                    QuotaIsFull = held.Count >= places;
                    if (!QuotaIsFull) held.Add(body.RootElement.GetProperty("metadata").GetProperty("name").GetString()!);
                }
                else if (request.Method == HttpMethod.Delete) held.Remove(job);
                else State = held.Contains(job) ? "failed" : "missing";
            }
            if (request.Method == HttpMethod.Post)
                return QuotaIsFull
                    ? new HttpResponseMessage(HttpStatusCode.Forbidden)
                    {
                        Content = new StringContent("{\"message\":\"forbidden: exceeded quota: ayrport-processor\"}")
                    }
                    : new HttpResponseMessage(HttpStatusCode.Created);
            if (request.Method == HttpMethod.Delete) return new HttpResponseMessage(DeleteStatus);
            var status = State switch
            {
                "succeeded" => "{\"status\":{\"succeeded\":1}}",
                "failed" => "{\"status\":{\"failed\":1}}",
                "running" => "{\"status\":{\"active\":1}}",
                _ => null
            };
            return status is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(status, Encoding.UTF8, "application/json")
                };
        }
    }

    private sealed class MemoryStorage : IProcessingStorage
    {
        private readonly ConcurrentDictionary<string, byte[]> objects = new();
        public string UploadBucket => "uploads";
        public string ReleaseBucket => "releases";
        public IEnumerable<string> Keys => objects.Keys;
        public bool FailDeletes { get; set; }

        /// <summary>Runs before each upload to the release bucket (a release's files being copied).</summary>
        public Func<Task>? BeforeReleaseUpload { get; set; }

        public async Task DeleteUnclaimedCopiesAsync(Guid uploadId, CancellationToken ct)
        {
            foreach (var prefix in new[] { GcsGameStorage.ReleaseKey(uploadId, ""), ReleaseEncodings.ObjectKey(uploadId, "") })
                foreach (var key in objects.Keys.Where(k => k.StartsWith(ReleaseBucket + "/" + prefix, StringComparison.Ordinal)))
                    await DeleteAsync(ReleaseBucket, key[(ReleaseBucket.Length + 1)..], ct);
        }

        public void Put(string bucket, string key, byte[] bytes) => objects[bucket + "/" + key] = bytes;

        public byte[] Get(string bucket, string key) => objects[bucket + "/" + key];

        public async Task UploadAsync(string bucket, string key, Stream content, string contentType,
            CancellationToken ct)
        {
            if (bucket == ReleaseBucket && BeforeReleaseUpload is { } before)
                await before();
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
            if (FailDeletes)
                throw new IOException("Storage is unavailable.");
            objects.TryRemove(bucket + "/" + key, out _);
            return Task.CompletedTask;
        }
    }

    /// <summary>The workspace's entitlements, or an Accounts outage on demand.</summary>
    private sealed class SwitchableEntitlements(IWorkspaceEntitlements inner) : IWorkspaceEntitlements
    {
        public bool Unavailable { get; set; }

        public Task<PublishingEntitlement?> GetAsync(string workspaceId, CancellationToken cancellationToken = default) =>
            Unavailable ? throw new AccountsUnavailableException(new HttpRequestException("Accounts is down."))
                : inner.GetAsync(workspaceId, cancellationToken);
    }

    private sealed class Transport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            send(request, ct);
    }
}
