using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Ayrport.Application.Retention;
using Ayrport.Api.Storage;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using static Ayrport.Tests.Retention.RetentionApi;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.Accounts;

namespace Ayrport.Tests.Retention;

/// <summary>
/// The retention policy: nothing is deleted unless an operator sets a period; a set period counts from the later
/// of the item entering its state and the period being set, so the studio's notice always gives a full period; the
/// worker removes storage first and rows after, idempotently, and fails closed.
/// </summary>
public sealed class RetentionPostgresTests
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    [PostgresFact]
    public async Task Nothing_is_removed_or_announced_while_every_period_is_empty()
    {
        await using var api = await StartAsync();
        var (lapsedWork, lapsedRelease) = await api.WorkAsync();
        var inactive = await api.ReleaseAsync(lapsedWork);
        var (hidden, hiddenRelease) = await api.WorkAsync();
        await api.HideAsync(hidden, api.Clock.GetUtcNow());
        var image = await api.ImageAsync(hidden);
        var upload = await StuckUploadAsync(api, lapsedWork);
        api.Lapse(api.Clock.GetUtcNow().AddDays(-400));

        await api.PassAsync();
        api.Clock.Advance(TimeSpan.FromDays(3650 * 2));
        var pass = await api.PassAsync();

        Assert.Equal(0, pass.LapsedReleases + pass.HiddenReleases + pass.InactiveReleases +
            pass.ExpiredUploads + pass.ExpiredImages + pass.DeletedReleases + pass.DeletedImages);
        foreach (var release in new[] { lapsedRelease, inactive, hiddenRelease })
        {
            Assert.True(Directory.Exists(api.ReleaseDirectory(release)));
            Assert.True(await api.DbAsync(db => db.WorkReleases.AnyAsync(r => r.Id == release && r.IsValidated)));
        }
        Assert.True(await api.DbAsync(db => db.WorkMedia.AnyAsync(m => m.Id == image && m.DeletedAt == null)));
        Assert.Equal(Ayrport.Infrastructure.Database.WorkUploadStatus.Pending,
            (await api.DbAsync(db => db.WorkUploads.SingleAsync(u => u.Id == upload))).Status);
        Assert.Empty(await api.DbAsync(db => db.RetentionPolicies.ToListAsync()));
        foreach (var work in new[] { lapsedWork, hidden })
        {
            var notice = await NoticeAsync(api, work, Owner);
            Assert.Equal(JsonValueKind.Null, notice.GetProperty("builds").ValueKind);
            Assert.Equal(0, notice.GetProperty("releases").GetArrayLength());
        }
    }

    [PostgresFact]
    public async Task ALeaseExcludesAnotherWorkerAndFencesAnExpiredOwnerWithoutHoldingAConnection()
    {
        await using var api = await StartAsync(Periods(("OrphanedUploadsDays", "7")));
        using var first = api.Services.CreateScope();
        using var second = api.Services.CreateScope();
        var a = first.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var b = second.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var key = $"release:{Guid.NewGuid():N}";
        await using var initial = await ProcessingLease.TryTakeAsync(a, key, default);
        Assert.NotNull(initial);
        Assert.Null(a.Database.CurrentTransaction);
        Assert.Equal(System.Data.ConnectionState.Closed, a.Database.GetDbConnection().State);
        Assert.Null(await ProcessingLease.TryTakeAsync(b, key, default));

        await b.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "ProcessingLeases" SET "ExpiresAt" = now() - interval '1 minute' WHERE "Resource" = {key}
            """);
        await using var replacement = await ProcessingLease.TryTakeAsync(b, key, default);
        Assert.NotNull(replacement);
        Assert.False(await initial.StillHeldAsync(default));
        Assert.True(await replacement.StillHeldAsync(default));
    }

    [PostgresFact]
    public async Task Only_old_untracked_temporary_objects_are_safe_to_reconcile()
    {
        await using var api = await StartAsync(Periods(("OrphanedUploadsDays", "7")));
        var (work, release) = await api.WorkAsync();
        var upload = await StuckUploadAsync(api, work);
        var image = await api.ImageAsync(work);
        var cutoff = api.Clock.GetUtcNow().AddDays(-7);
        var orphan = Guid.NewGuid();
        Task<bool> Eligible(string name, int days = -1, long? generation = 42) =>
            api.DbAsync(db => GcsWorkStorage.IsUntrackedAsync(db, new Google.Apis.Storage.v1.Data.Object
            {
                Name = name, TimeCreatedDateTimeOffset = cutoff.AddDays(days), Generation = generation
            }, cutoff, CancellationToken.None));

        Assert.False(await Eligible(GcsWorkStorage.SourceKey(upload)));
        Assert.False(await Eligible(GcsWorkStorage.OutputKey(upload)));
        Assert.False(await Eligible(GcsWorkStorage.OutputKey(release)));
        Assert.False(await Eligible(WorkMediaKeys.Output(image)));
        Assert.False(await Eligible(GcsWorkStorage.SourceKey(orphan), days: 1));
        Assert.False(await Eligible(WorkMediaKeys.Source(orphan), generation: null));
        Assert.False(await Eligible(GcsWorkStorage.ReleaseKey(orphan, "index.html")));
        Assert.False(await Eligible($"uploads/{orphan:N}/unknown"));
        Assert.False(await Eligible(GcsWorkStorage.PartKey(orphan), days: 1));
        Assert.False(await Eligible($"upload-parts/{orphan:N}/unknown"));
        Assert.True(await Eligible(GcsWorkStorage.PartKey(orphan)));
        Assert.True(await Eligible(GcsWorkStorage.SourceKey(orphan)));
        Assert.True(await Eligible(GcsWorkStorage.OutputKey(orphan)));
        Assert.True(await Eligible(WorkMediaKeys.Source(orphan)));
        Assert.True(await Eligible(WorkMediaKeys.Output(orphan)));
    }

    [PostgresFact]
    public async Task A_lapsed_workspaces_builds_get_a_full_period_of_notice_then_go_storage_first()
    {
        await using var api = await StartAsync(Periods(("LapsedPublishingDays", "30")));
        var (work, active) = await api.WorkAsync();
        var older = await api.ReleaseAsync(work);
        var image = await api.ImageAsync(work);
        // It lapsed long before the policy existed: the policy still gives the full 30 days from when it took effect.
        api.Lapse(api.Clock.GetUtcNow().AddDays(-100));
        var start = api.Clock.GetUtcNow();

        var before = await NoticeAsync(api, work, Member);
        Assert.Equal("publishing-ended", before.GetProperty("builds").GetProperty("reason").GetString());
        Assert.Equal(start.AddDays(30), RemoveAt(before));

        var first = await api.PassAsync();
        Assert.True(first.Ran);
        Assert.Equal(0, first.LapsedReleases);
        Assert.Equal(start.AddDays(-100), await api.DbAsync(db => db.WorkspaceRetention
            .Where(w => w.WorkspaceId == api.WorkspaceId).Select(w => w.PublishingLostAt).SingleAsync()));
        Assert.Equal(start.AddDays(30), RemoveAt(await NoticeAsync(api, work, Owner)));

        api.Clock.Set(start.AddDays(30) - TimeSpan.FromMinutes(1));
        Assert.Equal(0, (await api.PassAsync()).LapsedReleases);
        Assert.True(Directory.Exists(api.ReleaseDirectory(active)));

        api.Clock.Set(start.AddDays(30));
        var due = await api.PassAsync();
        Assert.Equal(2, due.LapsedReleases);
        Assert.Equal(2, due.DeletedReleases);
        Assert.Equal(4, due.DeletedFiles); // Each release has an index page and its schema 3 manifest.
        Assert.True(due.DeletedBytes > 0);
        foreach (var release in new[] { active, older })
        {
            Assert.False(Directory.Exists(api.ReleaseDirectory(release)));
            Assert.False(await api.DbAsync(db => db.ReleaseFiles.AnyAsync(f => f.ReleaseId == release)));
            Assert.False(await api.DbAsync(db => db.WorkReleases.AnyAsync(r => r.Id == release && r.IsValidated)));
        }
        var row = await api.DbAsync(db => db.Works.AsNoTracking().SingleAsync(g => g.Id == work));
        Assert.Null(row.ActiveReleaseId);
        Assert.False(row.IsPublished);
        // Only builds: the work and its images stay for a republish.
        Assert.True(await api.DbAsync(db => db.WorkMedia.AnyAsync(m => m.Id == image && m.DeletedAt == null)));
        Assert.Equal(JsonValueKind.Null, (await NoticeAsync(api, work, Owner)).GetProperty("builds").ValueKind);

        // Idempotent: the next pass finds nothing left to do.
        var again = await api.PassAsync();
        Assert.Equal(0, again.LapsedReleases + again.DeletedReleases + again.DeletedFiles);
    }

    [PostgresFact]
    public async Task A_right_restored_before_the_date_keeps_the_builds_and_resets_the_clock()
    {
        await using var api = await StartAsync(Periods(("LapsedPublishingDays", "10")));
        var (work, release) = await api.WorkAsync();
        var start = api.Clock.GetUtcNow();
        await api.PassAsync();
        api.Lapse();
        api.Clock.Advance(Day);
        await api.PassAsync();
        // The right ended at its paid-through time, which the worker records as the lapse.
        Assert.Equal(start.AddDays(10), RemoveAt(await NoticeAsync(api, work, Owner)));

        api.Restore();
        api.Clock.Advance(Day);
        await api.PassAsync();
        Assert.Null(await api.DbAsync(db => db.WorkspaceRetention.Where(w => w.WorkspaceId == api.WorkspaceId)
            .Select(w => w.PublishingLostAt).SingleAsync()));
        Assert.Equal(JsonValueKind.Null, (await NoticeAsync(api, work, Owner)).GetProperty("builds").ValueKind);

        api.Clock.Advance(TimeSpan.FromDays(30));
        Assert.Equal(0, (await api.PassAsync()).LapsedReleases);
        Assert.True(Directory.Exists(api.ReleaseDirectory(release)));

        // A new lapse starts a new period, from when it happened.
        api.Lapse();
        api.Clock.Advance(Day);
        await api.PassAsync();
        api.Clock.Advance(TimeSpan.FromDays(9) - TimeSpan.FromMinutes(1));
        Assert.Equal(0, (await api.PassAsync()).LapsedReleases);
        api.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, (await api.PassAsync()).LapsedReleases);
    }

    [PostgresFact]
    public async Task A_renewal_shorter_than_the_passes_interval_still_restarts_the_clock_at_the_new_lapse()
    {
        await using var api = await StartAsync(Periods(("LapsedPublishingDays", "10")));
        var (work, release) = await api.WorkAsync();
        var start = api.Clock.GetUtcNow();
        await api.PassAsync();
        api.Lapse();
        api.Clock.Advance(Day);
        await api.PassAsync();
        Assert.Equal(start.AddDays(10), RemoveAt(await NoticeAsync(api, work, Owner)));

        // Renewed for half an hour and lapsed again, all between two passes: no pass saw it active.
        api.Clock.Advance(Day * 3);
        var renewedUntil = api.Clock.GetUtcNow().AddMinutes(30);
        api.Lapse(renewedUntil);
        api.Clock.Advance(TimeSpan.FromHours(1));
        await api.PassAsync();
        Assert.Equal(renewedUntil, await api.DbAsync(db => db.WorkspaceRetention
            .Where(w => w.WorkspaceId == api.WorkspaceId).Select(w => w.PublishingLostAt).SingleAsync()));
        Assert.Equal(renewedUntil.AddDays(10), RemoveAt(await NoticeAsync(api, work, Owner)));

        // Not at the first lapse's date, but a full period after the new one.
        api.Clock.Set(start.AddDays(10));
        Assert.Equal(0, (await api.PassAsync()).LapsedReleases);
        Assert.True(Directory.Exists(api.ReleaseDirectory(release)));
        api.Clock.Set(renewedUntil.AddDays(10));
        Assert.Equal(1, (await api.PassAsync()).LapsedReleases);
    }

    [PostgresFact]
    public async Task A_hidden_works_builds_go_a_period_after_the_decision_or_the_policy_whichever_is_later()
    {
        await using var api = await StartAsync(Periods(("HiddenWorksDays", "7")));
        var start = api.Clock.GetUtcNow();
        var (old, oldRelease) = await api.WorkAsync();
        await api.HideAsync(old, start.AddDays(-20));
        var (recent, recentRelease) = await api.WorkAsync();
        var (cleared, clearedRelease) = await api.WorkAsync();
        await api.PassAsync();
        api.Clock.Advance(Day * 3);
        await api.HideAsync(recent, api.Clock.GetUtcNow());
        await api.HideAsync(cleared, api.Clock.GetUtcNow());

        var notice = await NoticeAsync(api, old, Owner);
        Assert.Equal("hidden", notice.GetProperty("builds").GetProperty("reason").GetString());
        Assert.Equal(start.AddDays(7), RemoveAt(notice));
        Assert.Equal(start.AddDays(10), RemoveAt(await NoticeAsync(api, recent, Owner)));

        // The moderator shows one again: it is no longer due.
        await api.DbAsync(db => db.Works.Where(g => g.Id == cleared)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, (DateTimeOffset?)null)));
        api.Clock.Set(start.AddDays(7));
        Assert.Equal(1, (await api.PassAsync()).HiddenReleases);
        Assert.False(Directory.Exists(api.ReleaseDirectory(oldRelease)));
        Assert.True(Directory.Exists(api.ReleaseDirectory(recentRelease)));
        api.Clock.Set(start.AddDays(10));
        Assert.Equal(1, (await api.PassAsync()).HiddenReleases);
        Assert.False(Directory.Exists(api.ReleaseDirectory(recentRelease)));
        Assert.True(Directory.Exists(api.ReleaseDirectory(clearedRelease)));
    }

    [PostgresFact]
    public async Task A_decision_that_changes_after_selection_protects_the_builds()
    {
        await using var api = await StartAsync(Periods(("HiddenWorksDays", "7")));
        var now = api.Clock.GetUtcNow();
        var (old, _) = await api.WorkAsync();
        var (lifted, liftedRelease) = await api.WorkAsync();
        var (replaced, replacedRelease) = await api.WorkAsync();
        foreach (var id in new[] { old, lifted, replaced })
            await api.HideAsync(id, now.AddDays(-9));
        var due = await api.DbAsync(db => new RetentionRepository(db)
            .HiddenWorksDueAsync(now.AddDays(-7), CancellationToken.None));
        Assert.Equal(3, due.Count);
        await api.DbAsync(db => db.Works.Where(g => g.Id != old)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, (DateTimeOffset?)null)));
        await api.HideAsync(replaced, now);
        Assert.Equal(1, await api.DbAsync(db => new RetentionRepository(db)
            .RemoveHiddenBuildsAsync(due, now, CancellationToken.None)));
        Assert.Equal(2, await api.DbAsync(db => db.WorkReleases.CountAsync(
            r => (r.Id == liftedRelease || r.Id == replacedRelease) && r.IsValidated)));
    }

    [PostgresFact]
    public async Task Inactive_releases_go_a_period_after_they_stop_being_active_never_the_active_release()
    {
        await using var api = await StartAsync(Periods(("InactiveReleasesDays", "10")));
        var start = api.Clock.GetUtcNow();
        var (work, first) = await api.WorkAsync();
        var second = await api.ReleaseAsync(work);
        await api.PassAsync();

        // Five days on, an editor makes the second release active: the first one's clock starts then.
        api.Clock.Advance(Day * 5);
        using (var activate = await api.SendAsync(HttpMethod.Put, api.Studio(work) + "/active-release", Owner,
                   System.Net.Http.Json.JsonContent.Create(new { releaseId = second })))
            Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
        var notice = await NoticeAsync(api, work, Owner);
        var releases = notice.GetProperty("releases").EnumerateArray().ToDictionary(
            r => r.GetProperty("releaseId").GetGuid(), r => r.GetProperty("removeAt").GetDateTimeOffset());
        Assert.Equal(new[] { first }, releases.Keys);
        Assert.Equal(start.AddDays(15), releases[first]);

        api.Clock.Set(start.AddDays(15) - TimeSpan.FromMinutes(1));
        Assert.Equal(0, (await api.PassAsync()).InactiveReleases);
        api.Clock.Set(start.AddDays(15));
        var pass = await api.PassAsync();
        Assert.Equal(1, pass.InactiveReleases);
        Assert.False(Directory.Exists(api.ReleaseDirectory(first)));
        Assert.True(Directory.Exists(api.ReleaseDirectory(second)));
        Assert.Equal(second, (await api.DbAsync(db => db.Works.SingleAsync(g => g.Id == work))).ActiveReleaseId);
    }

    [PostgresFact]
    public async Task An_activation_and_a_pass_removing_its_release_exclude_each_other()
    {
        await using var api = await StartAsync(Periods(("InactiveReleasesDays", "7")));
        var (work, first) = await api.WorkAsync();
        var second = await api.ReleaseAsync(work);
        await api.PassAsync();
        api.Clock.Advance(Day * 8); // the second release is due

        // Another transaction holds the work's row, so the activation stops at its write of the work.
        await using var scope = api.Services.CreateAsyncScope();
        var holder = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        await using var hold = await holder.Database.BeginTransactionAsync();
        await holder.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Works\" WHERE \"Id\" = {work} FOR UPDATE");
        var activation = api.SendAsync(HttpMethod.Put, api.Studio(work) + "/active-release", Owner,
            System.Net.Http.Json.JsonContent.Create(new { releaseId = second }));
        await UntilAsync(async () => await LockWaitsAsync(api) >= 1);
        // The pass starts while the activation is under way: having claimed the release, the activation makes the
        // pass wait for it (without the claim, the pass would invalidate the release and finish).
        var pass = Task.Run(api.PassAsync);
        await UntilAsync(async () => pass.IsCompleted || await LockWaitsAsync(api) >= 2);
        await hold.RollbackAsync();

        using var activated = await activation;
        Assert.Equal(HttpStatusCode.OK, activated.StatusCode);
        Assert.Equal(0, (await pass).InactiveReleases);
        var release = await api.DbAsync(db => db.WorkReleases.AsNoTracking().SingleAsync(r => r.Id == second));
        Assert.True(release.IsValidated);
        Assert.Null(release.InactiveSince);
        Assert.Equal(second, (await api.DbAsync(db => db.Works.AsNoTracking().SingleAsync(g => g.Id == work)))
            .ActiveReleaseId);
        Assert.True(Directory.Exists(api.ReleaseDirectory(second)));
        // The previous release's clock starts with the activation.
        Assert.Equal(api.Clock.GetUtcNow(), await api.DbAsync(db => db.WorkReleases.Where(r => r.Id == first)
            .Select(r => r.InactiveSince).SingleAsync()));
    }

    [PostgresFact]
    public async Task A_release_edit_that_races_activation_cannot_replace_the_live_notes()
    {
        var barrier = new ReleaseEditBarrier();
        await using var api = await StartAsync(services: services =>
            services.AddDbContext<AyrportDbContext>(options => options.AddInterceptors(barrier)));
        var (work, _) = await api.WorkAsync();
        await api.DbAsync(db => db.Works.Where(g => g.Id == work)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.Audience, WorkAudience.Public)));
        var release = await api.ReleaseAsync(work);
        api.Clock.Advance(Day);
        var edit = api.SendAsync(HttpMethod.Patch, api.Studio(work) + $"/releases/{release}", Owner,
            System.Net.Http.Json.JsonContent.Create(new { notes = "Late edit" }));
        await barrier.Editing.Task.WaitAsync(TimeSpan.FromSeconds(30));
        try
        {
            using var activation = await api.SendAsync(HttpMethod.Put, api.Studio(work) + "/active-release", Owner,
                System.Net.Http.Json.JsonContent.Create(new { releaseId = release }));
            Assert.Equal(HttpStatusCode.OK, activation.StatusCode);
        }
        finally
        {
            barrier.Resume.SetResult();
        }
        using var edited = await edit;
        Assert.Equal(HttpStatusCode.Conflict, edited.StatusCode);
        Assert.Null(await api.DbAsync(db => db.WorkReleases.Where(r => r.Id == release)
            .Select(r => r.Notes).SingleAsync()));
    }

    private sealed class ReleaseEditBarrier : SaveChangesInterceptor
    {
        public TaskCompletionSource Editing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<WorkReleaseRecord>()
                .Any(e => e.Property(r => r.Notes).IsModified))
            {
                Editing.TrySetResult();
                await Resume.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            }
            return result;
        }
    }

    /// <summary>
    /// Sessions of this test's database waiting for a lock, read outside any transaction (one caches what
    /// <c>pg_stat_activity</c> shows until it ends).
    /// </summary>
    private static Task<int> LockWaitsAsync(RetentionApi api) => api.DbAsync(db => db.Database.SqlQuery<int>($"""
        SELECT count(*)::int AS "Value" FROM pg_stat_activity
        WHERE datname = current_database() AND wait_event_type = 'Lock'
        """).SingleAsync());

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(50);
        }
    }

    [PostgresFact]
    public async Task Orphan_expiry_leaves_recent_work_live_media_and_releases_alone()
    {
        await using var api = await StartAsync(Periods(("OrphanedUploadsDays", "7")));
        var (work, release) = await api.WorkAsync();
        var start = api.Clock.GetUtcNow();
        await api.PassAsync();
        var old = start.AddDays(-9);
        var processing = await StuckUploadAsync(api, work, old);
        var referenced = await StuckUploadAsync(api, work, old);
        var live = Guid.NewGuid();
        api.Clock.Advance(TimeSpan.FromDays(7));
        await api.DbAsync(async db =>
        {
            var active = await db.WorkUploads.SingleAsync(u => u.Id == processing);
            active.Status = WorkUploadStatus.Processing;
            active.StartedAt = api.Clock.GetUtcNow().AddMinutes(-2);
            (await db.WorkUploads.SingleAsync(u => u.Id == referenced)).ReleaseId = release;
            db.WorkMedia.Add(new WorkMediaRecord
            {
                Id = live, WorkId = work, Kind = Ayrport.Domain.Media.WorkMediaKind.Screenshot,
                IsLive = true, AltText = "Live", Status = Ayrport.Domain.Media.WorkMediaStatus.Pending,
                SourceFormat = Ayrport.Domain.Media.ImageFormat.Png, SourceWidth = 640, SourceHeight = 360,
                SourceBytes = 10, SourceSha256 = new string('c', 64), CreatedBySubject = Owner, CreatedAt = old
            });
            await db.SaveChangesAsync();
        });
        var pass = await api.PassAsync();
        Assert.Equal((0, 0), (pass.ExpiredUploads, pass.ExpiredImages));
        Assert.True(await api.DbAsync(db => db.WorkReleases.AnyAsync(r => r.Id == release)));
        Assert.True(await api.DbAsync(db => db.WorkMedia.AnyAsync(m => m.Id == live && m.DeletedAt == null)));
    }

    [PostgresFact]
    public async Task Uploads_that_never_finished_expire_with_their_files()
    {
        await using var api = await StartAsync(Periods(("OrphanedUploadsDays", "1")));
        var (work, _) = await api.WorkAsync();
        var start = api.Clock.GetUtcNow();
        var stale = await StuckUploadAsync(api, work, start.AddDays(-5));
        await api.PassAsync();
        api.Clock.Advance(TimeSpan.FromHours(12));
        var recent = await StuckUploadAsync(api, work, api.Clock.GetUtcNow());
        var staleImage = Guid.NewGuid();
        await api.DbAsync(async db =>
        {
            db.WorkMedia.Add(new WorkMediaRecord
            {
                Id = staleImage, WorkId = work, Kind = Ayrport.Domain.Media.WorkMediaKind.Screenshot,
                AltText = "Stuck", Status = Ayrport.Domain.Media.WorkMediaStatus.Pending,
                SourceFormat = Ayrport.Domain.Media.ImageFormat.Png, SourceWidth = 640, SourceHeight = 360,
                SourceBytes = 10, SourceSha256 = new string('e', 64), CreatedBySubject = Owner,
                CreatedAt = start.AddDays(-3)
            });
            await db.SaveChangesAsync();
        });
        var source = Path.Combine(api.Root, "media-sources", staleImage.ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllBytesAsync(source, new byte[10]);

        api.Clock.Set(start.AddDays(1));
        var pass = await api.PassAsync();

        Assert.Equal((1, 1), (pass.ExpiredUploads, pass.ExpiredImages));
        var expired = await api.DbAsync(db => db.WorkUploads.AsNoTracking().SingleAsync(u => u.Id == stale));
        Assert.Equal((Ayrport.Infrastructure.Database.WorkUploadStatus.Failed, "upload-expired"),
            (expired.Status, expired.ErrorCode));
        Assert.NotNull(expired.ArtifactsDeletedAt);
        Assert.False(File.Exists(Path.Combine(api.Root, "uploads", stale.ToString("N") + ".zip")));
        Assert.True(File.Exists(Path.Combine(api.Root, "uploads", recent.ToString("N") + ".zip")));
        Assert.False(File.Exists(source));
        Assert.False(await api.DbAsync(db => db.WorkMedia.AnyAsync(m => m.Id == staleImage)));
    }

    [PostgresFact]
    public async Task The_files_of_a_deleted_workspace_go_with_the_next_cleanup()
    {
        await using var api = await StartAsync();
        var (work, release) = await api.WorkAsync();
        var older = await api.ReleaseAsync(work);
        var image = await api.ImageAsync(work);
        var (kept, keptRelease) = await api.WorkAsync();
        await api.DbAsync(db => db.Works.Where(g => g.Id == kept)
            .ExecuteUpdateAsync(set => set.SetProperty(g => g.WorkspaceId, "ws_other")));

        await using (var scope = api.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ITeamEraser>().EraseAsync(api.WorkspaceId, 1, default);
        var pass = await api.PassAsync();

        Assert.Equal((2, 1), (pass.DeletedReleases, pass.DeletedImages));
        foreach (var directory in new[] { api.ReleaseDirectory(release), api.ReleaseDirectory(older),
                     Path.Combine(api.Root, "media", image.ToString("N")) })
            Assert.False(Directory.Exists(directory) && Directory.EnumerateFiles(directory).Any(), directory);
        Assert.True(Directory.Exists(api.ReleaseDirectory(keptRelease)));
        using var details = await api.GetAsync(api.Studio(work), Owner);
        Assert.Equal(HttpStatusCode.NotFound, details.StatusCode);
    }

    [PostgresFact]
    public async Task A_workspace_that_is_suspended_deleted_or_unknown_starts_no_period_and_an_outage_removes_nothing()
    {
        var standings = new ScriptedStandings();
        await using var api = await StartAsync(Periods(("LapsedPublishingDays", "1")),
            services => services.AddScoped<IWorkspaceStandings>(_ => standings));
        var (_, release) = await api.WorkAsync();
        standings.Standings[api.WorkspaceId] = new WorkspaceStanding(false, null, Unconfirmed: true);
        await api.PassAsync();
        api.Clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(0, (await api.PassAsync()).LapsedReleases);
        Assert.False(await api.DbAsync(db => db.WorkspaceRetention.AnyAsync()));

        standings.Standings[api.WorkspaceId] = new WorkspaceStanding(false, api.Clock.GetUtcNow().AddDays(-2));
        standings.Down = true;
        var outage = await api.PassAsync();
        Assert.Equal((false, 0), (outage.StandingsChecked, outage.LapsedReleases));
        Assert.True(Directory.Exists(api.ReleaseDirectory(release)));

        standings.Down = false;
        Assert.Equal(1, (await api.PassAsync()).LapsedReleases);
        Assert.False(Directory.Exists(api.ReleaseDirectory(release)));
    }

    [PostgresFact]
    public async Task Replicas_take_turns()
    {
        await using var api = await StartAsync();
        var connection = await api.DbAsync(db => Task.FromResult(db.Database.GetConnectionString()!));
        await using var other = new NpgsqlConnection(connection);
        await other.OpenAsync();
        await using (var hold = new NpgsqlCommand(
                         "SELECT pg_advisory_lock(hashtextextended('ayrport:retention', 0))", other))
            await hold.ExecuteNonQueryAsync();

        Assert.False((await api.PassAsync()).Ran);

        await using (var release = new NpgsqlCommand(
                         "SELECT pg_advisory_unlock(hashtextextended('ayrport:retention', 0))", other))
            await release.ExecuteNonQueryAsync();
        Assert.True((await api.PassAsync()).Ran);
    }

    [PostgresFact]
    public async Task Only_the_works_editors_see_its_notice()
    {
        await using var api = await StartAsync(Periods(("LapsedPublishingDays", "30")));
        var (work, _) = await api.WorkAsync();
        api.Lapse();

        foreach (var subject in new[] { Owner, Member })
            Assert.Equal(HttpStatusCode.OK, (await api.GetAsync(api.Studio(work) + "/retention", subject)).StatusCode);
        foreach (var subject in new[] { Viewer, Stranger })
            Assert.Equal(HttpStatusCode.NotFound,
                (await api.GetAsync(api.Studio(work) + "/retention", subject)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await api.GetAsync(api.Studio(work) + "/retention", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await api.GetAsync($"/api/workspaces/ws_other/works/{work}/retention", Owner)).StatusCode);
    }

    private static Dictionary<string, string?> Periods(params (string Key, string Days)[] periods) =>
        periods.ToDictionary(p => "Retention:" + p.Key, p => (string?)p.Days);

    private static async Task<JsonElement> NoticeAsync(RetentionApi api, Guid work, string subject)
    {
        using var response = await api.GetAsync(api.Studio(work) + "/retention", subject);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static DateTimeOffset RemoveAt(JsonElement notice) =>
        notice.GetProperty("builds").GetProperty("removeAt").GetDateTimeOffset();

    /// <summary>A package upload still waiting for processing, its ZIP on disk.</summary>
    private static async Task<Guid> StuckUploadAsync(RetentionApi api, Guid work, DateTimeOffset? at = null)
    {
        var id = Guid.NewGuid();
        var path = Path.Combine(api.Root, "uploads", id.ToString("N") + ".zip");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        await api.DbAsync(async db =>
        {
            db.WorkUploads.Add(new WorkUploadRecord
            {
                Id = id, WorkId = work, WorkspaceId = api.WorkspaceId, CreatedBySubject = Owner,
                Status = Ayrport.Infrastructure.Database.WorkUploadStatus.Pending, ArchiveBytes = 3,
                ArchiveSha256 = new string('f', 64), ArchivePath = "uploads/" + id.ToString("N") + ".zip",
                CreatedAt = at ?? api.Clock.GetUtcNow()
            });
            await db.SaveChangesAsync();
        });
        return id;
    }
}
