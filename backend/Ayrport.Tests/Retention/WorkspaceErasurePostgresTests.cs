using Ayrport.Api.Storage;
using Ayrport.Application.Publishing;
using Ayrport.Application.Sharing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Accounts.Client;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Keys;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static Ayrport.Tests.TestSupport.StubAccounts;

namespace Ayrport.Tests.Retention;

/// <summary>
/// What is left of a workspace that Accounts deleted, in every table a workspace's works reach (docs/workspaces.md),
/// and that nothing else is ever erased. The model guard fails when a new table isn't part of the comparison.
/// </summary>
public sealed class WorkspaceErasurePostgresTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private const string Player = "parity-player";
    private const string Friend = "parity-friend";
    private const string Owner = "parity-owner";

    private const string Gone = "ws_deleted";
    private const string Bystander = "ws_bystander";

    /// <summary>
    /// Tables keyed to nothing a workspace owns.
    /// </summary>
    private static readonly Dictionary<string, string> NotCompared = new(StringComparer.Ordinal)
    {
        ["RetentionPolicies"] = "one row per retention category, for every workspace",
        ["FeedCursors"] = "how far the app has read Accounts' lists",
        ["UsageSettlements"] = "charges that Accounts hasn't confirmed, by reservation, deleted when it has",
        ["Profiles"] = "copies of what Accounts keeps, and its feed takes them away",
        ["ProfileRelations"] = "copies of the follows and blocks in Accounts",
        ["DeletedAccounts"] = "people Accounts deleted, by subject",
        ["AgentKeys"] = "the shared worker takes them away with the workspace",
        ["PlanEnds"] = "when a person's plan ends, by subject, and the shared worker clears it",
        ["WorkspaceAddresses"] = "addresses that workspaces had, which the shared packages keep and clear",
        ["NamedPlayers"] = "who shows their name, by subject, in no workspace or game",
        ["NotificationStates"] = "when a person last looked, by subject",
        ["NotificationReads"] = "what a person opened, by subject, and it says nothing of what it was",
        ["Jams"] = "run by operators, for every workspace",
        ["FeatureReceipts"] = "idempotency evidence for an operator request, without a workspace or title reference",
        ["SavedCollections"] = "which collections a person saved, by subject",
    };

    [Fact]
    public void Every_table_is_compared_or_has_a_reason()
    {
        using var db = Model();
        var tables = db.Model.GetEntityTypes().Select(e => e.GetTableName()!).Distinct().Order().ToList();
        var missing = tables.Where(t => !Snapshots.ContainsKey(t) && !NotCompared.ContainsKey(t)).ToList();
        Assert.True(missing.Count == 0,
            "Add these tables to the workspace erasure snapshot (or to NotCompared, with a reason): " +
            string.Join(", ", missing));
        Assert.Empty(Snapshots.Keys.Concat(NotCompared.Keys).Except(tables));
    }

    [PostgresFact]
    public async Task A_deleted_workspace_leaves_only_what_belongs_to_the_players()
    {
        await using var database = await MigratedAsync();
        var options = Options(database);
        var work = await SeedAsync(options, Gone);
        var other = await SeedAsync(options, Bystander);
        var before = await SnapshotAsync(options, Bystander, other);
        Assert.Equal("1", before["WorkspaceRetention"]);
        Assert.Equal("1", before["ArtifactTests"]);

        await using (var db = new AyrportDbContext(options))
        {
            var eraser = new WorkspaceEraser(db, TimeProvider.System);
            Assert.Equal([Bystander, Gone], await eraser.ListAsync(null, 100, default));
            Assert.Equal([Bystander], await eraser.ListAsync(null, 1, default));
            Assert.Equal([Gone], await eraser.ListAsync(Bystander, 100, default));
            await eraser.EraseAsync(Gone, 7, default);
            Assert.Equal([Bystander], await eraser.ListAsync(null, 100, default));
        }

        var left = await SnapshotAsync(options, Gone, work);
        Assert.Equal(Expected, left);
        Assert.Equal(before, await SnapshotAsync(options, Bystander, other));

        // A test already starting when the workspace was erased could finish writing its lease later.
        await using (var db = new AyrportDbContext(options))
        {
            db.ArtifactTests.Add(TestLease(Gone, work));
            await db.SaveChangesAsync();
            var eraser = new WorkspaceEraser(db, TimeProvider.System);
            Assert.Equal([Bystander, Gone], await eraser.ListAsync(null, 100, default));
            await eraser.EraseAsync(Gone, null, default);
            Assert.Equal([Bystander], await eraser.ListAsync(null, 100, default));
        }
        Assert.Equal(left, await SnapshotAsync(options, Gone, work));
        Assert.Equal(before, await SnapshotAsync(options, Bystander, other));
    }

    /// <summary>
    /// Everything a publisher can write has <see cref="Words"/> in the seed. After the erasure it is nowhere in the
    /// database but in the title beside a player's save. A new column has to be seeded, or be listed here.
    /// </summary>
    [PostgresFact]
    public async Task Nothing_that_the_publisher_wrote_is_left_but_the_title_beside_a_save()
    {
        await using var database = await MigratedAsync();
        var options = Options(database);
        await SeedAsync(options, Gone);
        await SeedAsync(options, Bystander);
        await using var db = new AyrportDbContext(options);

        string[] fixedValues =
        [
            "Works.Audience", "Works.Color", "Works.CreatorProduct", "Works.DisplayMode", "Works.InputDevices",
            "Works.Labels", "Works.LiveColor", "Works.LiveInputDevices", "Works.LiveLabels", "Works.LiveSuitability", "Works.Suitability",
            "Works.WorkspaceId",
            "WorkReleases.Sha256", "WorkReleases.StorageKey",
            "WorkUploads.ArchivePath", "WorkUploads.ArchiveSha256", "WorkUploads.CreatedBySubject", "WorkUploads.ErrorCode",
            "WorkUploads.Status", "WorkUploads.WorkspaceId",
            "WorkMedia.CreatedBySubject", "WorkMedia.ErrorCode", "WorkMedia.Kind", "WorkMedia.LiveKind",
            "WorkMedia.SourceFormat", "WorkMedia.SourceSha256", "WorkMedia.Status",
            "WorkBoards.Board", "WorkBoards.Format", "WorkBoards.Order"
        ];
        var unseeded = new List<string>();
        foreach (var table in new[] { "Works", "WorkReleases", "WorkUploads", "WorkMedia", "WorkBoards" })
        {
            var sql = $"""
                SELECT '{table}.' || c.column_name AS "Value" FROM information_schema.columns c
                WHERE c.table_name = '{table}' AND c.data_type IN ('character varying', 'text', 'ARRAY', 'json', 'jsonb')
                  AND NOT EXISTS (SELECT 1 FROM "{table}" t WHERE to_jsonb(t)->>c.column_name LIKE '%{Words(Gone)}%')
                """;
            unseeded.AddRange(await db.Database.SqlQueryRaw<string>(sql).ToListAsync());
        }
        Assert.Equal(fixedValues.Order(StringComparer.Ordinal), unseeded.Order(StringComparer.Ordinal));
        var bystander = await MentionsAsync(db, Words(Bystander));

        await new WorkspaceEraser(db, TimeProvider.System).EraseAsync(Gone, null, default);
        // The files of an image go first, then its row (WorkMediaCleanup).
        await db.WorkMedia.Where(m => m.DeletedAt != null).ExecuteDeleteAsync();

        Assert.Equal(["Works.LiveTitle", "Works.Slug"], await MentionsAsync(db, Words(Gone)));
        Assert.Equal(bystander, await MentionsAsync(db, Words(Bystander)));
    }

    /// <summary>The first title was published, played and saved. The other two show what is left without that.</summary>
    [PostgresFact]
    public async Task A_title_keeps_its_name_beside_saves_and_its_address_once_it_was_published()
    {
        await using var database = await MigratedAsync();
        var options = Options(database);
        var saved = await SeedAsync(options, Gone);
        var (draft, unsaved) = (Guid.NewGuid(), Guid.NewGuid());
        await using var db = new AyrportDbContext(options);
        db.Works.AddRange(
            new WorkRecord
            {
                Id = draft, WorkspaceId = Gone, Slug = "secret-plan", Title = "Secret plan", Description = "", CreatedAt = Start,
                UpdatedAt = Start
            },
            new WorkRecord
            {
                Id = unsaved, WorkspaceId = Gone, Slug = "short-story", Title = "Short story", Description = "",
                FirstPublishedAt = Start, CreatedAt = Start, UpdatedAt = Start
            });
        await db.SaveChangesAsync();
        // One that is offline for good already, but not erased.
        await db.Works.Where(g => g.Id == unsaved).ExecuteUpdateAsync(set => set.SetProperty(g => g.RetiredAt, Start));

        await new WorkspaceEraser(db, TimeProvider.System).EraseAsync(Gone, null, default);

        var rows = await db.Works.AsNoTracking().ToDictionaryAsync(g => g.Id);
        Assert.Equal(("", Words(Gone)), (rows[saved].Title, rows[saved].LiveTitle));
        Assert.Equal((draft.ToString(), "", ""), (rows[draft].Slug, rows[draft].Title, rows[draft].LiveTitle));
        Assert.Equal(("short-story", "", ""), (rows[unsaved].Slug, rows[unsaved].Title, rows[unsaved].LiveTitle));
        Assert.Equal(Start, rows[unsaved].RetiredAt);
    }

    /// <summary>The shared worker with Ayrport's eraser, and Accounts' answers behind the real client.</summary>
    [PostgresFact]
    public async Task Only_a_workspace_that_Accounts_says_is_deleted_is_erased()
    {
        await using var database = await MigratedAsync();
        var options = Options(database);
        var works = new Dictionary<string, Guid>();
        foreach (var workspace in new[] { Gone, Bystander, "ws_unknown" })
            works[workspace] = await SeedAsync(options, workspace);

        await RunWorkerAsync(options, """
            {"workspaces":[{"workspaceId":"ws_deleted","deleted":true,"v":7},{"workspaceId":"ws_bystander","deleted":false,"v":3}],
             "missing":["ws_unknown"]}
            """);

        await using var db = new AyrportDbContext(options);
        Assert.Equal([works[Gone]], await db.Works.Where(g => g.RetiredAt != null).Select(g => g.Id).ToListAsync());
        Assert.Equal([Bystander, "ws_unknown"], await db.Set<ApiKey>().Select(k => k.WorkspaceId).Order().ToListAsync());
        Assert.Equal(4, await db.WorkReleases.CountAsync(r => r.IsValidated));
    }

    /// <summary>An answer that is late, partial or about something else says nothing about any of them.</summary>
    [PostgresTheory]
    [InlineData("", 503)]
    [InlineData("""{"error":"no"}""", 403)]
    [InlineData("not json", 200)]
    [InlineData("""{"workspaces":[],"missing":[]}""", 200)]
    [InlineData("""{"workspaces":[{"workspaceId":"ws_deleted","deleted":true,"v":7}],"missing":[]}""", 200)]
    [InlineData("""{"workspaces":[{"workspaceId":"ws_deleted","deleted":true,"v":7},{"workspaceId":"ws_other","deleted":true,"v":7}],"missing":[]}""", 200)]
    [InlineData("""{"workspaces":[{"workspaceId":"ws_deleted","deleted":true,"v":7},{"workspaceId":"ws_deleted","deleted":true,"v":7}],"missing":["ws_bystander"]}""", 200)]
    [InlineData("""{"workspaces":[],"missing":["ws_deleted","ws_bystander"]}""", 200)]
    public async Task Without_a_complete_answer_nothing_is_erased(string answer, int status)
    {
        await using var database = await MigratedAsync();
        var options = Options(database);
        var work = await SeedAsync(options, Gone);
        var other = await SeedAsync(options, Bystander);
        var before = (await SnapshotAsync(options, Gone, work), await SnapshotAsync(options, Bystander, other));

        await RunWorkerAsync(options, answer, status);

        Assert.Equal(before.Item1, await SnapshotAsync(options, Gone, work));
        Assert.Equal(before.Item2, await SnapshotAsync(options, Bystander, other));
    }

    private static async Task RunWorkerAsync(DbContextOptions<AyrportDbContext> options, string answer, int status = 200)
    {
        var asked = 0;
        var accounts = new StubAccounts(request =>
        {
            if (request.RequestUri!.AbsolutePath != "/v1/workspaces/state") return Json("", System.Net.HttpStatusCode.NotFound);
            asked++;
            return Json(answer, (System.Net.HttpStatusCode)status);
        });
        await using var services = new ServiceCollection().AddSingleton(TimeProvider.System)
            .AddScoped(_ => new AyrportDbContext(options)).AddSingleton(new WorkspaceClient(accounts.Transport, App.Id))
            .AddScoped<ITeamEraser, WorkspaceEraser>().BuildServiceProvider();
        using var worker = new AccountsWorker<AyrportDbContext>(services.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System, NullLogger<AccountsWorker<AyrportDbContext>>.Instance);
        await worker.RunAsync(default);
        Assert.Equal(1, asked);
    }

    private static async Task<TemporaryDatabase> MigratedAsync()
    {
        var database = await TemporaryDatabase.CreateAsync(PostgresFactAttribute.ServerConnectionString);
        await using var db = new AyrportDbContext(Options(database));
        await db.Database.MigrateAsync();
        return database;
    }

    private static DbContextOptions<AyrportDbContext> Options(TemporaryDatabase database) =>
        new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options;

    /// <summary>What the workspace's publisher writes everywhere. Only letters, so that JSON doesn't change it.</summary>
    private static string Words(string workspaceId) => "words-of-" + workspaceId.Replace('_', '-');

    /// <summary>The columns of the whole database that contain the words, as <c>Table.Column</c>.</summary>
    private static async Task<IReadOnlyList<string>> MentionsAsync(AyrportDbContext db, string words)
    {
        var found = new List<string>();
        foreach (var table in db.Model.GetEntityTypes().Select(e => e.GetTableName()!).Distinct())
        {
            var sql = $"""
                SELECT DISTINCT '{table}.' || c.key AS "Value" FROM "{table}" t, jsonb_each_text(to_jsonb(t)) c
                WHERE c.value LIKE '%{words}%'
                """;
            found.AddRange(await db.Database.SqlQueryRaw<string>(sql).ToListAsync());
        }
        return [.. found.Order(StringComparer.Ordinal)];
    }

    private static readonly Dictionary<string, string> Expected = new(StringComparer.Ordinal)
    {
        ["Works"] = "published=False audience=Private retired=True active=False",
        ["WorkReleases"] = "invalidated, invalidated",
        // The cleanup deletes the files of a release and an image, and then these rows.
        ["ReleaseFiles"] = "4",
        ["ReleasePreviews"] = "0",
        ["WorkMedia"] = "Ready:deleted",
        ["WorkMediaRenditions"] = "1",
        ["Bookmarks"] = "1",
        ["Exhibitions"] = "1",
        ["PendingVersions"] = "0",
        ["WorkDrafts"] = "0",
        // The cleanup deletes the file, and then this row.
        ["WorkDraftFiles"] = "expired=True",
        // A tombstoned title retains its monotonic version counter until the row is removed.
        ["ReleaseRevisions"] = "1",
        ["ProjectSources"] = "0",
        ["ProjectSourceFiles"] = "0",
        ["RemixGrants"] = "0",
        ["RemixCopies"] = "0",
        ["MediaJobs"] = "0",
        ["MediaCharges"] = "0",
        ["AiCallDays"] = "0",
        ["MediaAssetOrigins"] = "0",
        ["WorkspaceAssets"] = "0",
        ["WorkspaceBlobs"] = "1",
        ["WorkUploads"] = "Failed:invalid-zip, Failed:work-retired, Failed:work-retired, Ready:",
        ["WorkPlayGrants"] = "0",
        ["WorkShareInvitations"] = "",
        ["ArtifactTests"] = "0",
        ["WorkLaunches"] = "0",
        ["Previews"] = "active=False retired=True",
        ["PreviewRevisions"] = "0",
        ["PreviewLaunches"] = "0",
        ["PreviewCompletions"] = "1",
        ["SeenCards"] = "1",
        ["DiscussionSettings"] = "0",
        ["WorkComments"] = "0",
        ["CommentLikes"] = "0",
        ["WorkRooms"] = "0",
        ["WorkRoomPlayers"] = "0",
        ["WorkRoomMessages"] = "0",
        ["WorkSocketTickets"] = "0",
        ["WorkSaves"] = "1",
        ["WorkSaveMutations"] = "1",
        ["WorkPreferences"] = "1",
        ["WorkBoards"] = "1",
        ["WorkScores"] = "1",
        ["WorkAchievementUnlocks"] = "1",
        ["WorkPlayDays"] = "0",
        ["WorkDayPlayers"] = "0",
        ["WorkPlays"] = "0",
        ["WorkErrors"] = "0",
        ["PlayerRecentWorks"] = "1",
        ["WorkLikes"] = "1",
        ["JamEntries"] = "0",
        ["JamVotes"] = "0",
        ["DownloadUsage"] = "0",
        ["WorkspaceRetention"] = "0"
    };

    /// <summary>One table's rows for a workspace and its work, as text without ids.</summary>
    private delegate Task<string> Snapshot(AyrportDbContext db, string workspaceId, Guid workId);

    private static readonly Dictionary<string, Snapshot> Snapshots = new(StringComparer.Ordinal)
    {
        ["Works"] = async (db, _, work) =>
        {
            var g = await db.Works.AsNoTracking().SingleAsync(x => x.Id == work);
            return $"published={g.IsPublished} audience={g.Audience} retired={g.RetiredAt != null} " +
                   $"active={g.ActiveReleaseId != null}";
        },
        ["WorkReleases"] = async (db, _, work) => Join((await db.WorkReleases.AsNoTracking()
                .Where(r => r.WorkId == work).ToListAsync()).Select(r => r.IsValidated ? "validated" : "invalidated")),
        ["ReleasePreviews"] = (db, _, work) => Count(db.Set<ReleasePreviewRecord>().Where(d =>
            db.WorkReleases.Any(r => r.Id == d.ReleaseId && r.WorkId == work))),
        ["ReleaseFiles"] = (db, _, work) => Count(db.ReleaseFiles.Where(f =>
            db.WorkReleases.Any(r => r.Id == f.ReleaseId && r.WorkId == work))),
        ["WorkMedia"] = async (db, _, work) => Join((await db.WorkMedia.AsNoTracking()
                .Where(m => m.WorkId == work).ToListAsync())
            .Select(m => m.Status + ":" + (m.DeletedAt == null ? "kept" : "deleted"))),
        ["WorkMediaRenditions"] = (db, _, work) => Count(db.WorkMediaRenditions.Where(r =>
            db.WorkMedia.Any(m => m.Id == r.MediaId && m.WorkId == work))),
        ["Bookmarks"] = (db, _, work) => Count(db.Set<BookmarkRecord>().Where(b => b.WorkId == work)),
        ["Exhibitions"] = (db, _, work) => Count(db.Set<ExhibitionRecord>().Where(e => e.CoverId == work)),
        ["PendingVersions"] = (db, _, work) => Count(db.PendingVersions.Where(w => w.WorkId == work)),
        ["ReleaseRevisions"] = (db, _, work) => Count(db.ReleaseRevisions.Where(s => s.WorkId == work)),
        ["ProjectSources"] = (db, _, work) => Count(db.ProjectSources.Where(s => s.WorkId == work)),
        ["ProjectSourceFiles"] = (db, _, work) => Count(db.ProjectSourceFiles.Where(link =>
            db.WorkDraftFiles.Any(f => f.Id == link.FileId && f.WorkId == work))),
        ["RemixGrants"] = (db, workspace, _) => Count(db.RemixGrants.Where(g => g.WorkspaceId == workspace)),
        ["RemixCopies"] = (db, workspace, _) => Count(db.RemixCopies.Where(c => c.WorkspaceId == workspace)),
        ["MediaJobs"] = (db, workspace, _) => Count(db.Set<MediaJob>().Where(j => j.WorkspaceId == workspace)),
        ["MediaCharges"] = (db, workspace, _) => Count(db.Set<MediaCharge>().Where(c => c.Workspace == MediaCharge.Hash(workspace))),
        ["AiCallDays"] = (db, workspace, _) => Count(db.AiCallDays.Where(d => d.WorkspaceId == workspace)),
        ["MediaAssetOrigins"] = (db, _, work) => Count(db.Set<MediaAssetOrigin>().Where(o =>
            db.WorkMedia.Any(m => m.WorkId == work && m.Id == o.MediaId))),
        ["WorkspaceAssets"] = (db, workspace, _) => Count(db.WorkspaceAssets.Where(a => a.WorkspaceId == workspace)),
        ["WorkspaceBlobs"] = (db, workspace, _) => Count(db.WorkspaceBlobs.Where(b => b.WorkspaceId == workspace)),
        ["WorkDrafts"] = (db, _, work) => Count(db.WorkDrafts.Where(d => d.WorkId == work)),
        ["WorkDraftFiles"] = async (db, _, work) => Join((await db.WorkDraftFiles.AsNoTracking().Where(f => f.WorkId == work)
            .ToListAsync()).Select(f => $"expired={f.ExpiresAt != null}")),
        ["WorkUploads"] = async (db, _, work) => Join((await db.WorkUploads.AsNoTracking()
                .Where(u => u.WorkId == work).ToListAsync())
            .Select(u => u.Status + ":" + u.ErrorCode).Order(StringComparer.Ordinal)),
        ["WorkPlayGrants"] = (db, _, work) => Count(db.WorkPlayGrants.Where(g => g.WorkId == work)),
        ["WorkShareInvitations"] = async (db, _, work) => Join((await db.WorkShareInvitations.AsNoTracking()
            .Where(i => i.WorkId == work).OrderBy(i => i.Email).ToListAsync()).Select(i => i.Email + ":" + i.Status)),
        ["ArtifactTests"] = (db, workspace, _) => Count(db.ArtifactTests.Where(t => t.WorkspaceId == workspace)),
        ["WorkLaunches"] = (db, _, work) => Count(db.WorkLaunches.Where(l => l.WorkId == work)),
        ["Previews"] = async (db, _, work) =>
        {
            var t = await db.Previews.AsNoTracking().SingleAsync(t => t.WorkId == work);
            return $"active={t.ActiveRevisionId != null} retired={t.RetiredAt != null}";
        },
        ["PreviewRevisions"] = (db, _, work) => Count(db.PreviewRevisions.Where(r =>
            db.Previews.Any(t => t.Id == r.PreviewId && t.WorkId == work))),
        ["PreviewLaunches"] = (db, _, work) => Count(db.PreviewLaunches.Where(l => l.WorkId == work)),
        ["PreviewCompletions"] = (db, _, work) => Count(db.PreviewCompletions.Where(c => c.WorkId == work)),
        ["SeenCards"] = (db, _, work) => Count(db.SeenCards.Where(c => c.WorkId == work)),
        ["DiscussionSettings"] = (db, _, work) => Count(db.Set<DiscussionSetting>().Where(s => s.WorkId == work)),
        ["WorkComments"] = (db, _, work) => Count(db.Set<WorkComment>().Where(c => c.WorkId == work)),
        ["CommentLikes"] = (db, _, work) => Count(db.Set<CommentLike>().Where(l => l.WorkId == work)),
        ["WorkRooms"] = (db, _, work) => Count(db.WorkRooms.Where(r => r.WorkId == work)),
        ["WorkRoomPlayers"] = (db, _, work) => Count(db.WorkRoomPlayers.Where(p =>
            db.WorkRooms.Any(r => r.Id == p.RoomId && r.WorkId == work))),
        ["WorkRoomMessages"] = (db, _, work) => Count(db.WorkRoomMessages.Where(m =>
            db.WorkRooms.Any(r => r.Id == m.RoomId && r.WorkId == work))),
        ["WorkSocketTickets"] = (db, _, work) => Count(db.WorkSocketTickets.Where(t => t.WorkId == work)),
        ["WorkSaves"] = (db, _, work) => Count(db.WorkSaves.Where(s => s.WorkId == work)),
        ["WorkSaveMutations"] = (db, _, work) => Count(db.WorkSaveMutations.Where(m => m.WorkId == work)),
        ["WorkPreferences"] = (db, _, work) => Count(db.WorkPreferences.Where(p => p.WorkId == work)),
        ["WorkBoards"] = (db, _, work) => Count(db.WorkBoards.Where(b => b.WorkId == work)),
        ["WorkScores"] = (db, _, work) => Count(db.WorkScores.Where(s => s.WorkId == work)),
        ["WorkAchievementUnlocks"] = (db, _, work) => Count(db.WorkAchievementUnlocks.Where(u => u.WorkId == work)),
        ["WorkPlayDays"] = (db, _, work) => Count(db.WorkPlayDays.Where(d => d.WorkId == work)),
        ["WorkDayPlayers"] = (db, _, work) => Count(db.WorkDayPlayers.Where(p => p.WorkId == work)),
        ["WorkPlays"] = (db, _, work) => Count(db.WorkPlays.Where(p => p.WorkId == work)),
        ["WorkErrors"] = (db, _, work) => Count(db.WorkErrors.Where(e => e.WorkId == work)),
        ["PlayerRecentWorks"] = (db, _, work) => Count(db.PlayerRecentWorks.Where(r => r.WorkId == work)),
        ["WorkLikes"] = (db, _, work) => Count(db.WorkLikes.Where(l => l.WorkId == work)),
        ["JamEntries"] = (db, _, work) => Count(db.JamEntries.Where(e => e.WorkId == work)),
        ["JamVotes"] = (db, _, work) => Count(db.JamVotes.Where(v => v.WorkId == work)),
        ["DownloadUsage"] = (db, workspace, _) =>
            Count(db.Downloads.Where(u => u.WorkspaceId == workspace)),
        ["WorkspaceRetention"] = (db, workspace, _) =>
            Count(db.WorkspaceRetention.Where(r => r.WorkspaceId == workspace))
    };

    private static async Task<Dictionary<string, string>> SnapshotAsync(DbContextOptions<AyrportDbContext> options,
        string workspaceId, Guid workId)
    {
        await using var db = new AyrportDbContext(options);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (table, snapshot) in Snapshots)
            result[table] = await snapshot(db, workspaceId, workId);
        return result;
    }

    private static async Task<string> Count<T>(IQueryable<T> rows) => (await rows.CountAsync()).ToString();

    private static string Join(IEnumerable<string> rows) => string.Join(", ", rows);

    private static ArtifactTestRecord TestLease(string workspaceId, Guid work) => new()
    {
        Id = Guid.NewGuid(), WorkId = work, WorkspaceId = workspaceId, Subject = Owner,
        Revision = Guid.NewGuid(), TicketHash = Hash(), SessionHash = Hash(), ExpiresAt = Start.AddMinutes(15)
    };

    /// <summary>
    /// A public work of the workspace with something in every table a work reaches: an active release and a second build,
    /// an image, uploads in every state, a people share and share invitations, a launch, a room with its
    /// presence, messages and socket ticket, players' data and plays; and the workspace's API key, delivery meter and
    /// retention record. What the publisher writes is <see cref="Words"/>.
    /// </summary>
    private static async Task<Guid> SeedAsync(DbContextOptions<AyrportDbContext> options, string workspaceId)
    {
        await using var db = new AyrportDbContext(options);
        var work = Guid.NewGuid();
        var (active, waiting) = (Guid.NewGuid(), Guid.NewGuid());
        var media = Guid.NewGuid();
        var room = Guid.NewGuid();
        var today = DateOnly.FromDateTime(Start.UtcDateTime);
        var words = Words(workspaceId);
        var row = new WorkRecord
        {
            Id = work, WorkspaceId = workspaceId, Slug = words, Title = words, Description = words,
            Audience = WorkAudience.Public, IsPublished = true, ActiveReleaseId = active, Controls = words, Tags = [words],
            ContentNotes = words, SupportUrl = "https://example.com/" + words, Color = "#ff00aa", AchievementsJson = $"[\"{words}\"]",
            FirstPublishedAt = Start, CreatedAt = Start, UpdatedAt = Start
        };
        row.GoLive();
        db.Works.Add(row);
        var profile = new ArtifactProfile("play", ["game"], [], [], [new ArtifactPreview("five", "challenge", words, 30, words)]);
        foreach (var (release, version) in new[] { (active, "1"), (waiting, "2") })
        {
            db.WorkReleases.Add(new WorkReleaseRecord
            {
                Id = release, WorkId = work, Sha256 = Hash(), StorageKey = "releases/" + release.ToString("N"),
                IsValidated = true, CreatedAt = Start, ValidatedAt = Start, Version = words + version,
                Notes = words,
                ArtifactJson = profile.ToJson(),
                InactiveSince = release == active ? null : Start
            });
            var package = new ProcessedPackage("index.html", Hash(),
                [new("index.html", 10, Hash()), new("previews/five/index.html", 10, Hash())], 20);
            db.Set<ReleasePreviewRecord>().Add(ReleasePreviewRecord.From(release,
                new PackageDeclarations(profile).Samples.Single(), 0, package));
            db.ReleaseFiles.AddRange(package.Files.Select(f => new ReleaseFileRecord
            {
                ReleaseId = release, Path = f.Path, Bytes = f.Bytes, Sha256 = f.Sha256
            }));
        }
        db.WorkMedia.Add(new WorkMediaRecord
        {
            Id = media, WorkId = work, Kind = WorkMediaKind.Screenshot, AltText = words, Caption = words,
            LiveAltText = words, LiveCaption = words,
            Status = WorkMediaStatus.Ready, SourceFormat = ImageFormat.Png, SourceWidth = 640, SourceHeight = 360,
            SourceBytes = 100, SourceSha256 = Hash(), CreatedBySubject = Owner, CreatedAt = Start, IsLive = true
        });
        db.WorkMediaRenditions.Add(new WorkMediaRenditionRecord
        {
            MediaId = media, Name = "full", Width = 640, Height = 360, Bytes = 100, Sha256 = Hash()
        });
        foreach (var (status, version, error) in new[]
                 {
                     (WorkUploadStatus.Pending, "1", (string?)null), (WorkUploadStatus.Processing, "2", null),
                     (WorkUploadStatus.Ready, "3", null), (WorkUploadStatus.Failed, "4", "invalid-zip")
                 })
        {
            var upload = Guid.NewGuid();
            db.WorkUploads.Add(new WorkUploadRecord
            {
                Id = upload, WorkId = work, WorkspaceId = workspaceId, CreatedBySubject = Owner, Status = status,
                ArchiveBytes = 10, ArchiveSha256 = Hash(), ArchivePath = "uploads/" + upload.ToString("N"),
                ErrorCode = error, ErrorFile = error is null ? null : words + ".pem", Version = words + version, CreatedAt = Start,
                FinishedAt = status is WorkUploadStatus.Ready or WorkUploadStatus.Failed ? Start : null,
                ReleaseId = status == WorkUploadStatus.Ready ? active : null
            });
        }
        db.WorkPlayGrants.Add(new WorkPlayGrantRecord
        {
            Id = Guid.NewGuid(), WorkId = work, Subject = Friend, Email = $"friend@{words}.example.com"
        });
        foreach (var (email, status) in new[]
                 {
                     ($"pending@{words}.example.com", InvitationStatus.Pending),
                     ($"friend@{words}.example.com", InvitationStatus.Accepted)
                 })
            db.WorkShareInvitations.Add(new WorkShareInvitationRecord
            {
                Id = Guid.NewGuid(), WorkId = work, Email = email, Status = status, TokenHash = Hash(),
                InvitedBySubject = Owner, InvitedByName = words, CreatedAt = Start, ExpiresAt = Start.AddDays(7),
                RespondedAt = status == InvitationStatus.Accepted ? Start : null,
                RespondedBySubject = status == InvitationStatus.Accepted ? Friend : null
            });
        db.ArtifactTests.Add(TestLease(workspaceId, work));
        db.WorkLaunches.Add(new WorkLaunchRecord
        {
            Id = Guid.NewGuid(), WorkId = work, ReleaseId = active, Subject = Player, TicketHash = Hash(),
            SessionHash = Hash(), TicketExpiresAt = Start.AddMinutes(1), SessionExpiresAt = Start.AddMinutes(15),
            RedeemedAt = Start
        });
        db.WorkRooms.Add(new WorkRoomRecord
        {
            Id = room, WorkId = work, Creator = Player, ExpiresAt = Start.AddHours(2), Sequence = 1
        });
        db.WorkRoomPlayers.Add(new WorkRoomPlayerRecord { RoomId = room, Subject = Player, SeenAt = Start });
        db.WorkRoomMessages.Add(new WorkRoomMessageRecord
        {
            RoomId = room, Sequence = 1, PlayerId = "p", RequestId = "m1", DataJson = "{}"
        });
        db.WorkSocketTickets.Add(new WorkSocketTicketRecord
        {
            Hash = Hash(), WorkId = work, RoomId = room, Subject = Player, ExpiresAt = Start.AddMinutes(1)
        });
        db.WorkSaves.Add(new WorkSaveRecord
        {
            WorkId = work, Subject = Player, Slot = "main", DataJson = "{}", Revision = Guid.NewGuid(),
            UpdatedAt = Start
        });
        db.WorkSaveMutations.Add(new WorkSaveMutationRecord
        {
            WorkId = work, Subject = Player, RequestKey = "k", Slot = "main", DataSha256 = Hash(), Precondition = "*",
            Revision = Guid.NewGuid(), UpdatedAt = Start, CreatedAt = Start
        });
        db.WorkPreferences.Add(new WorkPreferencesRecord
        {
            WorkId = work, Subject = Player, DataJson = "{}", Revision = 1, UpdatedAt = Start
        });
        db.WorkBoards.Add(new WorkBoardRecord
        {
            WorkId = work, Board = "main", Title = words, Order = "descending", Format = "integer", CreatedAt = Start,
            UpdatedAt = Start
        });
        db.WorkScores.Add(new WorkScoreRecord
        {
            WorkId = work, Board = "main", Subject = Player, PlayerId = "p", Score = 1, UpdatedAt = Start
        });
        db.WorkAchievementUnlocks.Add(new WorkAchievementUnlockRecord
        {
            WorkId = work, SubjectHash = PlayStatsStore.SubjectHash(Player), Achievement = "first", UnlockedAt = Start
        });
        db.WorkPlayDays.Add(new WorkPlayDayRecord
        {
            WorkId = work, Day = today, Plays = 1, SignedInPlays = 1, Players = 1
        });
        db.WorkDayPlayers.Add(new WorkDayPlayerRecord
        {
            WorkId = work, Day = today, SubjectHash = PlayStatsStore.SubjectHash(Player)
        });
        db.WorkPlays.Add(new WorkPlayRecord { LaunchId = Guid.NewGuid(), WorkId = work, Day = today });
        db.WorkErrors.Add(new WorkErrorRecord { WorkId = work, Day = today, Type = "TypeError", File = words + ".js", Plays = 1 });
        db.SeenCards.Add(new SeenCardRecord { Subject = Player, CardId = work, WorkId = work, SeenAt = Start });
        db.PlayerRecentWorks.Add(new PlayerRecentWorkRecord
        {
            Subject = Player, WorkId = work, LastPlayedAt = Start, Plays = 1
        });
        db.WorkLikes.Add(new WorkLikeRecord { WorkId = work, Subject = Player, CreatedAt = Start });
        var jam = new JamRecord { Id = Guid.NewGuid(), Title = "Jam", Theme = "Light", Description = "" };
        db.Jams.Add(jam);
        db.JamEntries.Add(new JamEntryRecord { JamId = jam.Id, WorkId = work, WorkspaceId = workspaceId, EnteredAt = Start });
        db.JamVotes.Add(new JamVoteRecord { JamId = jam.Id, WorkId = work, Subject = Player, VotedAt = Start });
        db.WorkDrafts.Add(new WorkDraftRecord { WorkId = work, Content = $$"""{"text":"{{words}}"}""", UpdatedAt = Start });
        db.RemixGrants.Add(new RemixGrant
        {
            Id = Guid.NewGuid(), SourceWorkId = work, ReleaseId = active, WorkspaceId = workspaceId,
            Grantor = Owner, Credit = words, Terms = words, TermsVersion = "v1",
            Components = ["levels"], Digest = Hash(), CreatedAt = Start, WithdrawnAt = Start
        });
        db.RemixCopies.Add(new RemixCopy
        {
            WorkId = work, WorkspaceId = workspaceId, GrantId = Guid.NewGuid(), RequestId = Guid.NewGuid(),
            Recipient = Owner, Grantor = Friend, SourceWorkId = Guid.NewGuid(), ReleaseId = Guid.NewGuid(),
            Credit = words, Terms = words, TermsVersion = "v1", Components = ["levels"], Digest = Hash(), CreatedAt = Start
        });
        var assetVersion = Guid.NewGuid();
        db.Set<MediaAssetOrigin>().Add(new MediaAssetOrigin { VersionId = assetVersion, MediaId = media });
        db.WorkspaceAssets.Add(new WorkspaceAsset
        {
            Id = assetVersion, AssetId = Guid.NewGuid(), Version = 1, WorkspaceId = workspaceId,
            Name = words, Rights = words, Tags = [words], Kind = "graphics", ContentType = "application/json",
            CreatedAt = Start, Blob = new WorkspaceBlob
            {
                Id = Guid.NewGuid(), WorkspaceId = workspaceId, Sha256 = new string('b', 64), Bytes = 2, Stored = true
            }
        });
        var source = Guid.NewGuid();
        var attachment = Guid.NewGuid();
        db.ProjectSources.Add(new ProjectSourceRecord
        {
            Id = source, WorkId = work, Revision = Guid.NewGuid(), Compiler = "ember-v1/free",
            Content = "{}", Bytes = 2, InputSha256 = new string('a', 64)
        });
        db.ProjectSourceFiles.Add(new ProjectSourceFileRecord { SourceId = source, FileId = attachment });
        db.Set<MediaJob>().Add(new MediaJob
        {
            Id = Guid.NewGuid(), WorkId = work, WorkspaceId = workspaceId, Subject = Owner,
            Operation = "image", Model = "test", Notice = "test", Prompt = words, CreatedAt = Start, ExpiresAt = Start.AddDays(1)
        });
        db.Set<MediaCharge>().Add(new MediaCharge
        {
            Id = Guid.NewGuid(), Workspace = MediaCharge.Hash(workspaceId), Request = MediaCharge.Hash(words), CreatedAt = Start
        });
        db.AiCallDays.Add(new AiCallDay { WorkspaceId = workspaceId, Day = DateOnly.FromDateTime(Start.UtcDateTime), Calls = 2 });
        db.WorkDraftFiles.Add(new WorkDraftFileRecord
        {
            Id = attachment, WorkId = work, Sha256 = new string('d', 64), Bytes = 1, Stored = true
        });
        db.Set<BookmarkRecord>().Add(new BookmarkRecord
        {
            Owner = Player, WorkId = work, SavedAt = Start
        });
        db.Set<ExhibitionRecord>().Add(new ExhibitionRecord
        {
            Id = Guid.NewGuid(), Owner = Player, CoverId = work, Title = "A collection",
            ItemsJson = System.Text.Json.JsonSerializer.Serialize(new[] { new { Id = work } }), UpdatedAt = Start
        });
        db.Set<ApiKey>().Add(new ApiKey
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, Subject = Owner, Name = "CI", Prefix = "test",
            Hash = Hash(), Scopes = [AgentScopes.Read], CreatedAt = Start, ExpiresAt = Start.AddDays(30)
        });
        db.Downloads.Add(TestDownloads.Of(workspaceId, 10, Start));
        db.WorkspaceRetention.Add(new WorkspaceRetentionRecord { WorkspaceId = workspaceId, PublishingLostAt = Start });
        await db.SaveChangesAsync();
        await PublicationActivity.SeedAsync(db, work, Player, Start);
        return work;
    }

    private static string Hash() => Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()).PadRight(64, '0');

    private static AyrportDbContext Model() => new(new DbContextOptionsBuilder<AyrportDbContext>()
        .UseNpgsql("Host=model-only").Options);
}
