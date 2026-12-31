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
/// What is left of a workspace that Accounts deleted, in every table a workspace's games reach (docs/workspaces.md),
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
        ["UsageSettlements"] = "used by apps that charge for usage",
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
        var game = await SeedAsync(options, Gone);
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

        var left = await SnapshotAsync(options, Gone, game);
        Assert.Equal(Expected, left);
        Assert.Equal(before, await SnapshotAsync(options, Bystander, other));

        // A test already starting when the workspace was erased could finish writing its lease later.
        await using (var db = new AyrportDbContext(options))
        {
            db.ArtifactTests.Add(TestLease(Gone, game));
            await db.SaveChangesAsync();
            var eraser = new WorkspaceEraser(db, TimeProvider.System);
            Assert.Equal([Bystander, Gone], await eraser.ListAsync(null, 100, default));
            await eraser.EraseAsync(Gone, null, default);
            Assert.Equal([Bystander], await eraser.ListAsync(null, 100, default));
        }
        Assert.Equal(left, await SnapshotAsync(options, Gone, game));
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
        db.Games.Add(new GameRecord
        {
            Id = Guid.NewGuid(), WorkspaceId = Gone, Slug = "a-story", Title = "A story", Description = "", CreatedAt = Start,
            Kind = PublicationKinds.Story, Work = Story(Words(Gone)), LiveWork = Story(Words(Gone)), UpdatedAt = Start
        });
        await db.SaveChangesAsync();

        string[] fixedValues =
        [
            "Games.Audience", "Games.Color", "Games.CreatorProduct", "Games.DisplayMode", "Games.InputDevices", "Games.Kind",
            "Games.Labels", "Games.LiveColor", "Games.LiveInputDevices", "Games.LiveLabels", "Games.LiveStory", "Games.LiveSuitability", "Games.Story", "Games.Suitability", "Games.WorkspaceId",
            "GameReleases.Sha256", "GameReleases.StorageKey",
            "GameUploads.ArchivePath", "GameUploads.ArchiveSha256", "GameUploads.CreatedBySubject", "GameUploads.ErrorCode",
            "GameUploads.Status", "GameUploads.WorkspaceId",
            "GameMedia.CreatedBySubject", "GameMedia.ErrorCode", "GameMedia.Kind", "GameMedia.LiveKind",
            "GameMedia.SourceFormat", "GameMedia.SourceSha256", "GameMedia.Status",
            "GameBoards.Board", "GameBoards.Format", "GameBoards.Order"
        ];
        var unseeded = new List<string>();
        foreach (var table in new[] { "Games", "GameReleases", "GameUploads", "GameMedia", "GameBoards" })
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
        // The files of an image go first, then its row (GameMediaCleanup).
        await db.GameMedia.Where(m => m.DeletedAt != null).ExecuteDeleteAsync();

        Assert.Equal(["Games.LiveTitle", "Games.Slug"], await MentionsAsync(db, Words(Gone)));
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
        db.Games.AddRange(
            new GameRecord
            {
                Id = draft, WorkspaceId = Gone, Slug = "secret-plan", Title = "Secret plan", Description = "", CreatedAt = Start,
                UpdatedAt = Start
            },
            new GameRecord
            {
                Id = unsaved, WorkspaceId = Gone, Slug = "short-story", Title = "Short story", Description = "",
                Kind = PublicationKinds.Story, Work = Story("Ann"), LiveWork = Story("Ann"), FirstPublishedAt = Start,
                CreatedAt = Start, UpdatedAt = Start
            });
        await db.SaveChangesAsync();
        // One that is offline for good already, but not erased.
        await db.Games.Where(g => g.Id == unsaved).ExecuteUpdateAsync(set => set.SetProperty(g => g.RetiredAt, Start));

        await new WorkspaceEraser(db, TimeProvider.System).EraseAsync(Gone, null, default);

        var rows = await db.Games.AsNoTracking().ToDictionaryAsync(g => g.Id);
        Assert.Equal(("", Words(Gone)), (rows[saved].Title, rows[saved].LiveTitle));
        Assert.Equal((draft.ToString(), "", ""), (rows[draft].Slug, rows[draft].Title, rows[draft].LiveTitle));
        Assert.Equal(("short-story", "", ""), (rows[unsaved].Slug, rows[unsaved].Title, rows[unsaved].LiveTitle));
        Assert.Equal(("", ""), (rows[unsaved].Work!.Author, rows[unsaved].LiveWork!.Credits));
        Assert.Equal(Start, rows[unsaved].RetiredAt);
    }

    /// <summary>The shared worker with Ayrport's eraser, and Accounts' answers behind the real client.</summary>
    [PostgresFact]
    public async Task Only_a_workspace_that_Accounts_says_is_deleted_is_erased()
    {
        await using var database = await MigratedAsync();
        var options = Options(database);
        var games = new Dictionary<string, Guid>();
        foreach (var workspace in new[] { Gone, Bystander, "ws_unknown" })
            games[workspace] = await SeedAsync(options, workspace);

        await RunWorkerAsync(options, """
            {"workspaces":[{"workspaceId":"ws_deleted","deleted":true,"v":7},{"workspaceId":"ws_bystander","deleted":false,"v":3}],
             "missing":["ws_unknown"]}
            """);

        await using var db = new AyrportDbContext(options);
        Assert.Equal([games[Gone]], await db.Games.Where(g => g.RetiredAt != null).Select(g => g.Id).ToListAsync());
        Assert.Equal([Bystander, "ws_unknown"], await db.Set<ApiKey>().Select(k => k.WorkspaceId).Order().ToListAsync());
        Assert.Equal(4, await db.GameReleases.CountAsync(r => r.IsValidated));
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
        var game = await SeedAsync(options, Gone);
        var other = await SeedAsync(options, Bystander);
        var before = (await SnapshotAsync(options, Gone, game), await SnapshotAsync(options, Bystander, other));

        await RunWorkerAsync(options, answer, status);

        Assert.Equal(before.Item1, await SnapshotAsync(options, Gone, game));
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

    private static WorkMetadata Story(string author) => new() { Author = author, Language = "en", Minutes = 1, Credits = author, Accessibility = [author] };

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
        ["Games"] = "published=False audience=Private retired=True active=False",
        ["GameReleases"] = "invalidated, invalidated",
        // The cleanup deletes the files of a release and an image, and then these rows.
        ["ReleaseFiles"] = "2",
        ["ReleaseGamelets"] = "0",
        ["GameMedia"] = "Ready:deleted",
        ["GameMediaRenditions"] = "1",
        ["AudioAssets"] = "Failed, Failed, Failed, Ready",
        ["Bookmarks"] = "1",
        ["Exhibitions"] = "1",
        ["PendingWorks"] = "0",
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
        ["AudioAssetOrigins"] = "0",
        ["MediaAssetOrigins"] = "0",
        ["WorkspaceAssets"] = "0",
        ["WorkspaceBlobs"] = "1",
        ["GameUploads"] = "Failed:game-retired, Failed:game-retired, Failed:invalid-zip, Ready:",
        ["GamePlayGrants"] = "0",
        ["GameShareInvitations"] = "",
        ["ArtifactTests"] = "0",
        ["GameLaunches"] = "0",
        ["Gamelets"] = "active=False retired=True",
        ["GameletRevisions"] = "0",
        ["GameletLaunches"] = "0",
        ["GameletCompletions"] = "1",
        ["SeenCards"] = "1",
        ["DiscussionSettings"] = "0",
        ["GameComments"] = "0",
        ["CommentLikes"] = "0",
        ["GameRooms"] = "0",
        ["GameRoomPlayers"] = "0",
        ["GameRoomMessages"] = "0",
        ["GameSocketTickets"] = "0",
        ["GameSaves"] = "1",
        ["GameSaveMutations"] = "1",
        ["GamePreferences"] = "1",
        ["GameBoards"] = "1",
        ["GameScores"] = "1",
        ["GameAchievementUnlocks"] = "1",
        ["GamePlayDays"] = "0",
        ["GameDayPlayers"] = "0",
        ["GamePlays"] = "0",
        ["GameErrors"] = "0",
        ["PlayerRecentGames"] = "1",
        ["GameLikes"] = "1",
        ["JamEntries"] = "0",
        ["JamVotes"] = "0",
        ["DownloadUsage"] = "0",
        ["WorkspaceRetention"] = "0"
    };

    /// <summary>One table's rows for a workspace and its game, as text without ids.</summary>
    private delegate Task<string> Snapshot(AyrportDbContext db, string workspaceId, Guid gameId);

    private static readonly Dictionary<string, Snapshot> Snapshots = new(StringComparer.Ordinal)
    {
        ["Games"] = async (db, _, game) =>
        {
            var g = await db.Games.AsNoTracking().SingleAsync(x => x.Id == game);
            return $"published={g.IsPublished} audience={g.Audience} retired={g.RetiredAt != null} " +
                   $"active={g.ActiveReleaseId != null}";
        },
        ["GameReleases"] = async (db, _, game) => Join((await db.GameReleases.AsNoTracking()
                .Where(r => r.GameId == game).ToListAsync()).Select(r => r.IsValidated ? "validated" : "invalidated")),
        ["ReleaseGamelets"] = (db, _, game) => Count(db.Set<ReleaseGameletRecord>().Where(d =>
            db.GameReleases.Any(r => r.Id == d.ReleaseId && r.GameId == game))),
        ["ReleaseFiles"] = (db, _, game) => Count(db.ReleaseFiles.Where(f =>
            db.GameReleases.Any(r => r.Id == f.ReleaseId && r.GameId == game))),
        ["GameMedia"] = async (db, _, game) => Join((await db.GameMedia.AsNoTracking()
                .Where(m => m.GameId == game).ToListAsync())
            .Select(m => m.Status + ":" + (m.DeletedAt == null ? "kept" : "deleted"))),
        ["GameMediaRenditions"] = (db, _, game) => Count(db.GameMediaRenditions.Where(r =>
            db.GameMedia.Any(m => m.Id == r.MediaId && m.GameId == game))),
        ["AudioAssets"] = async (db, _, game) => Join(await db.AudioAssets.Where(a => a.GameId == game)
            .OrderBy(a => a.Status).Select(a => a.Status).ToListAsync()),
        ["Bookmarks"] = (db, _, game) => Count(db.Set<BookmarkRecord>().Where(b => b.GameId == game)),
        ["Exhibitions"] = (db, _, game) => Count(db.Set<ExhibitionRecord>().Where(e => e.CoverId == game)),
        ["PendingWorks"] = (db, _, game) => Count(db.PendingWorks.Where(w => w.GameId == game)),
        ["ReleaseRevisions"] = (db, _, game) => Count(db.ReleaseRevisions.Where(s => s.GameId == game)),
        ["ProjectSources"] = (db, _, game) => Count(db.ProjectSources.Where(s => s.GameId == game)),
        ["ProjectSourceFiles"] = (db, _, game) => Count(db.ProjectSourceFiles.Where(link =>
            db.WorkDraftFiles.Any(f => f.Id == link.FileId && f.GameId == game))),
        ["RemixGrants"] = (db, workspace, _) => Count(db.RemixGrants.Where(g => g.WorkspaceId == workspace)),
        ["RemixCopies"] = (db, workspace, _) => Count(db.RemixCopies.Where(c => c.WorkspaceId == workspace)),
        ["MediaJobs"] = (db, workspace, _) => Count(db.Set<MediaJob>().Where(j => j.WorkspaceId == workspace)),
        ["MediaCharges"] = (db, workspace, _) => Count(db.Set<MediaCharge>().Where(c => c.Workspace == MediaCharge.Hash(workspace))),
        ["AudioAssetOrigins"] = (db, _, game) => Count(db.Set<AudioAssetOrigin>().Where(o =>
            db.AudioAssets.Any(a => a.GameId == game && a.Id == o.AudioId))),
        ["MediaAssetOrigins"] = (db, _, game) => Count(db.Set<MediaAssetOrigin>().Where(o =>
            db.GameMedia.Any(m => m.GameId == game && m.Id == o.MediaId))),
        ["WorkspaceAssets"] = (db, workspace, _) => Count(db.WorkspaceAssets.Where(a => a.WorkspaceId == workspace)),
        ["WorkspaceBlobs"] = (db, workspace, _) => Count(db.WorkspaceBlobs.Where(b => b.WorkspaceId == workspace)),
        ["WorkDrafts"] = (db, _, game) => Count(db.WorkDrafts.Where(d => d.GameId == game)),
        ["WorkDraftFiles"] = async (db, _, game) => Join((await db.WorkDraftFiles.AsNoTracking().Where(f => f.GameId == game)
            .ToListAsync()).Select(f => $"expired={f.ExpiresAt != null}")),
        ["GameUploads"] = async (db, _, game) => Join((await db.GameUploads.AsNoTracking()
                .Where(u => u.GameId == game).ToListAsync())
            .Select(u => u.Status + ":" + u.ErrorCode).Order(StringComparer.Ordinal)),
        ["GamePlayGrants"] = (db, _, game) => Count(db.GamePlayGrants.Where(g => g.GameId == game)),
        ["GameShareInvitations"] = async (db, _, game) => Join((await db.GameShareInvitations.AsNoTracking()
            .Where(i => i.GameId == game).OrderBy(i => i.Email).ToListAsync()).Select(i => i.Email + ":" + i.Status)),
        ["ArtifactTests"] = (db, workspace, _) => Count(db.ArtifactTests.Where(t => t.WorkspaceId == workspace)),
        ["GameLaunches"] = (db, _, game) => Count(db.GameLaunches.Where(l => l.GameId == game)),
        ["Gamelets"] = async (db, _, game) =>
        {
            var t = await db.Gamelets.AsNoTracking().SingleAsync(t => t.GameId == game);
            return $"active={t.ActiveRevisionId != null} retired={t.RetiredAt != null}";
        },
        ["GameletRevisions"] = (db, _, game) => Count(db.GameletRevisions.Where(r =>
            db.Gamelets.Any(t => t.Id == r.GameletId && t.GameId == game))),
        ["GameletLaunches"] = (db, _, game) => Count(db.GameletLaunches.Where(l => l.GameId == game)),
        ["GameletCompletions"] = (db, _, game) => Count(db.GameletCompletions.Where(c => c.GameId == game)),
        ["SeenCards"] = (db, _, game) => Count(db.SeenCards.Where(c => c.GameId == game)),
        ["DiscussionSettings"] = (db, _, game) => Count(db.Set<DiscussionSetting>().Where(s => s.GameId == game)),
        ["GameComments"] = (db, _, game) => Count(db.Set<GameComment>().Where(c => c.GameId == game)),
        ["CommentLikes"] = (db, _, game) => Count(db.Set<CommentLike>().Where(l => l.GameId == game)),
        ["GameRooms"] = (db, _, game) => Count(db.GameRooms.Where(r => r.GameId == game)),
        ["GameRoomPlayers"] = (db, _, game) => Count(db.GameRoomPlayers.Where(p =>
            db.GameRooms.Any(r => r.Id == p.RoomId && r.GameId == game))),
        ["GameRoomMessages"] = (db, _, game) => Count(db.GameRoomMessages.Where(m =>
            db.GameRooms.Any(r => r.Id == m.RoomId && r.GameId == game))),
        ["GameSocketTickets"] = (db, _, game) => Count(db.GameSocketTickets.Where(t => t.GameId == game)),
        ["GameSaves"] = (db, _, game) => Count(db.GameSaves.Where(s => s.GameId == game)),
        ["GameSaveMutations"] = (db, _, game) => Count(db.GameSaveMutations.Where(m => m.GameId == game)),
        ["GamePreferences"] = (db, _, game) => Count(db.GamePreferences.Where(p => p.GameId == game)),
        ["GameBoards"] = (db, _, game) => Count(db.GameBoards.Where(b => b.GameId == game)),
        ["GameScores"] = (db, _, game) => Count(db.GameScores.Where(s => s.GameId == game)),
        ["GameAchievementUnlocks"] = (db, _, game) => Count(db.GameAchievementUnlocks.Where(u => u.GameId == game)),
        ["GamePlayDays"] = (db, _, game) => Count(db.GamePlayDays.Where(d => d.GameId == game)),
        ["GameDayPlayers"] = (db, _, game) => Count(db.GameDayPlayers.Where(p => p.GameId == game)),
        ["GamePlays"] = (db, _, game) => Count(db.GamePlays.Where(p => p.GameId == game)),
        ["GameErrors"] = (db, _, game) => Count(db.GameErrors.Where(e => e.GameId == game)),
        ["PlayerRecentGames"] = (db, _, game) => Count(db.PlayerRecentGames.Where(r => r.GameId == game)),
        ["GameLikes"] = (db, _, game) => Count(db.GameLikes.Where(l => l.GameId == game)),
        ["JamEntries"] = (db, _, game) => Count(db.JamEntries.Where(e => e.GameId == game)),
        ["JamVotes"] = (db, _, game) => Count(db.JamVotes.Where(v => v.GameId == game)),
        ["DownloadUsage"] = (db, workspace, _) =>
            Count(db.Downloads.Where(u => u.WorkspaceId == workspace)),
        ["WorkspaceRetention"] = (db, workspace, _) =>
            Count(db.WorkspaceRetention.Where(r => r.WorkspaceId == workspace))
    };

    private static async Task<Dictionary<string, string>> SnapshotAsync(DbContextOptions<AyrportDbContext> options,
        string workspaceId, Guid gameId)
    {
        await using var db = new AyrportDbContext(options);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (table, snapshot) in Snapshots)
            result[table] = await snapshot(db, workspaceId, gameId);
        return result;
    }

    private static async Task<string> Count<T>(IQueryable<T> rows) => (await rows.CountAsync()).ToString();

    private static string Join(IEnumerable<string> rows) => string.Join(", ", rows);

    private static ArtifactTestRecord TestLease(string workspaceId, Guid game) => new()
    {
        Id = Guid.NewGuid(), GameId = game, WorkspaceId = workspaceId, Subject = Owner,
        Revision = Guid.NewGuid(), TicketHash = Hash(), SessionHash = Hash(), ExpiresAt = Start.AddMinutes(15)
    };

    /// <summary>
    /// A public game of the workspace with something in every table a game reaches: an active release and a second build,
    /// an image, uploads in every state, a people share and share invitations, a launch, a room with its
    /// presence, messages and socket ticket, players' data and plays; and the workspace's API key, delivery meter and
    /// retention record. What the publisher writes is <see cref="Words"/>.
    /// </summary>
    private static async Task<Guid> SeedAsync(DbContextOptions<AyrportDbContext> options, string workspaceId)
    {
        await using var db = new AyrportDbContext(options);
        var game = Guid.NewGuid();
        var (active, waiting) = (Guid.NewGuid(), Guid.NewGuid());
        var media = Guid.NewGuid();
        var room = Guid.NewGuid();
        var today = DateOnly.FromDateTime(Start.UtcDateTime);
        var words = Words(workspaceId);
        var row = new GameRecord
        {
            Id = game, WorkspaceId = workspaceId, Slug = words, Title = words, Description = words,
            Audience = GameAudience.Public, IsPublished = true, ActiveReleaseId = active, Controls = words, Tags = [words],
            ContentNotes = words, SupportUrl = "https://example.com/" + words, Color = "#ff00aa", AchievementsJson = $"[\"{words}\"]",
            FirstPublishedAt = Start, CreatedAt = Start, UpdatedAt = Start
        };
        row.GoLive();
        db.Games.Add(row);
        foreach (var (release, version) in new[] { (active, "1"), (waiting, "2") })
        {
            db.GameReleases.Add(new GameReleaseRecord
            {
                Id = release, GameId = game, Sha256 = Hash(), StorageKey = "releases/" + release.ToString("N"),
                IsValidated = true, CreatedAt = Start, ValidatedAt = Start, Version = words + version,
                Notes = words,
                NativeJson = release == waiting ? $"[\"{words}\"]" : null,
                StoryManifestJson = release == waiting ? $"[\"{words}\"]" : null,
                ArtifactJson = release == active ? new ArtifactProfile("play", ["game"], [], [],
                    [new ArtifactPreview("five", "challenge", words, 30, words)]).ToJson() : null,
                InactiveSince = release == active ? null : Start
            });
            db.Set<ReleaseGameletRecord>().Add(ReleaseGameletRecord.From(release,
                new("five", words, words, 30, null, Mode: "challenge"), 0,
                new ProcessedPackage("index.html", Hash(), [new("previews/five/index.html", 10, Hash())], 10)));
            db.ReleaseFiles.Add(new ReleaseFileRecord
            {
                ReleaseId = release, Path = "index.html", Bytes = 10, Sha256 = Hash()
            });
        }
        db.GameMedia.Add(new GameMediaRecord
        {
            Id = media, GameId = game, Kind = GameMediaKind.Screenshot, AltText = words, Caption = words,
            LiveAltText = words, LiveCaption = words,
            Status = GameMediaStatus.Ready, SourceFormat = ImageFormat.Png, SourceWidth = 640, SourceHeight = 360,
            SourceBytes = 100, SourceSha256 = Hash(), CreatedBySubject = Owner, CreatedAt = Start, IsLive = true
        });
        db.GameMediaRenditions.Add(new GameMediaRenditionRecord
        {
            MediaId = media, Name = "full", Width = 640, Height = 360, Bytes = 100, Sha256 = Hash()
        });
        foreach (var (status, version, error) in new[]
                 {
                     (GameUploadStatus.Pending, "1", (string?)null), (GameUploadStatus.Processing, "2", null),
                     (GameUploadStatus.Ready, "3", null), (GameUploadStatus.Failed, "4", "invalid-zip")
                 })
        {
            var upload = Guid.NewGuid();
            db.GameUploads.Add(new GameUploadRecord
            {
                Id = upload, GameId = game, WorkspaceId = workspaceId, CreatedBySubject = Owner, Status = status,
                ArchiveBytes = 10, ArchiveSha256 = Hash(), ArchivePath = "uploads/" + upload.ToString("N"),
                ErrorCode = error, Version = words + version, CreatedAt = Start,
                FinishedAt = status is GameUploadStatus.Ready or GameUploadStatus.Failed ? Start : null,
                ReleaseId = status == GameUploadStatus.Ready ? active : null
            });
        }
        db.GamePlayGrants.Add(new GamePlayGrantRecord
        {
            Id = Guid.NewGuid(), GameId = game, Subject = Friend, Email = $"friend@{words}.example.com"
        });
        foreach (var (email, status) in new[]
                 {
                     ($"pending@{words}.example.com", InvitationStatus.Pending),
                     ($"friend@{words}.example.com", InvitationStatus.Accepted)
                 })
            db.GameShareInvitations.Add(new GameShareInvitationRecord
            {
                Id = Guid.NewGuid(), GameId = game, Email = email, Status = status, TokenHash = Hash(),
                InvitedBySubject = Owner, InvitedByName = words, CreatedAt = Start, ExpiresAt = Start.AddDays(7),
                RespondedAt = status == InvitationStatus.Accepted ? Start : null,
                RespondedBySubject = status == InvitationStatus.Accepted ? Friend : null
            });
        db.ArtifactTests.Add(TestLease(workspaceId, game));
        db.GameLaunches.Add(new GameLaunchRecord
        {
            Id = Guid.NewGuid(), GameId = game, ReleaseId = active, Subject = Player, TicketHash = Hash(),
            SessionHash = Hash(), TicketExpiresAt = Start.AddMinutes(1), SessionExpiresAt = Start.AddMinutes(15),
            RedeemedAt = Start
        });
        db.GameRooms.Add(new GameRoomRecord
        {
            Id = room, GameId = game, Creator = Player, ExpiresAt = Start.AddHours(2), Sequence = 1
        });
        db.GameRoomPlayers.Add(new GameRoomPlayerRecord { RoomId = room, Subject = Player, SeenAt = Start });
        db.GameRoomMessages.Add(new GameRoomMessageRecord
        {
            RoomId = room, Sequence = 1, PlayerId = "p", RequestId = "m1", DataJson = "{}"
        });
        db.GameSocketTickets.Add(new GameSocketTicketRecord
        {
            Hash = Hash(), GameId = game, RoomId = room, Subject = Player, ExpiresAt = Start.AddMinutes(1)
        });
        db.GameSaves.Add(new GameSaveRecord
        {
            GameId = game, Subject = Player, Slot = "main", DataJson = "{}", Revision = Guid.NewGuid(),
            UpdatedAt = Start
        });
        db.GameSaveMutations.Add(new GameSaveMutationRecord
        {
            GameId = game, Subject = Player, RequestKey = "k", Slot = "main", DataSha256 = Hash(), Precondition = "*",
            Revision = Guid.NewGuid(), UpdatedAt = Start, CreatedAt = Start
        });
        db.GamePreferences.Add(new GamePreferencesRecord
        {
            GameId = game, Subject = Player, DataJson = "{}", Revision = 1, UpdatedAt = Start
        });
        db.GameBoards.Add(new GameBoardRecord
        {
            GameId = game, Board = "main", Title = words, Order = "descending", Format = "integer", CreatedAt = Start,
            UpdatedAt = Start
        });
        db.GameScores.Add(new GameScoreRecord
        {
            GameId = game, Board = "main", Subject = Player, PlayerId = "p", Score = 1, UpdatedAt = Start
        });
        db.GameAchievementUnlocks.Add(new GameAchievementUnlockRecord
        {
            GameId = game, SubjectHash = PlayStatsStore.SubjectHash(Player), Achievement = "first", UnlockedAt = Start
        });
        db.GamePlayDays.Add(new GamePlayDayRecord
        {
            GameId = game, Day = today, Plays = 1, SignedInPlays = 1, Players = 1
        });
        db.GameDayPlayers.Add(new GameDayPlayerRecord
        {
            GameId = game, Day = today, SubjectHash = PlayStatsStore.SubjectHash(Player)
        });
        db.GamePlays.Add(new GamePlayRecord { LaunchId = Guid.NewGuid(), GameId = game, Day = today });
        db.GameErrors.Add(new GameErrorRecord { GameId = game, Day = today, Type = "TypeError", File = words + ".js", Plays = 1 });
        db.SeenCards.Add(new SeenCardRecord { Subject = Player, CardId = game, GameId = game, SeenAt = Start });
        db.PlayerRecentGames.Add(new PlayerRecentGameRecord
        {
            Subject = Player, GameId = game, LastPlayedAt = Start, Plays = 1
        });
        db.GameLikes.Add(new GameLikeRecord { GameId = game, Subject = Player, CreatedAt = Start });
        var jam = new JamRecord { Id = Guid.NewGuid(), Title = "Jam", Theme = "Light", Description = "" };
        db.Jams.Add(jam);
        db.JamEntries.Add(new JamEntryRecord { JamId = jam.Id, GameId = game, WorkspaceId = workspaceId, EnteredAt = Start });
        db.JamVotes.Add(new JamVoteRecord { JamId = jam.Id, GameId = game, Subject = Player, VotedAt = Start });
        db.WorkDrafts.Add(new WorkDraftRecord { GameId = game, Content = $$"""{"text":"{{words}}"}""", UpdatedAt = Start });
        db.RemixGrants.Add(new RemixGrant
        {
            Id = Guid.NewGuid(), SourceGameId = game, ReleaseId = active, WorkspaceId = workspaceId,
            Grantor = Owner, Kind = "game", Credit = words, Terms = words, TermsVersion = "v1",
            Components = ["levels"], Digest = Hash(), CreatedAt = Start, WithdrawnAt = Start
        });
        db.RemixCopies.Add(new RemixCopy
        {
            GameId = game, WorkspaceId = workspaceId, GrantId = Guid.NewGuid(), RequestId = Guid.NewGuid(),
            Recipient = Owner, Grantor = Friend, SourceGameId = Guid.NewGuid(), ReleaseId = Guid.NewGuid(),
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
            Id = source, GameId = game, Revision = Guid.NewGuid(), Compiler = "ember-v1/free",
            Content = "{}", Bytes = 2, InputSha256 = new string('a', 64)
        });
        db.ProjectSourceFiles.Add(new ProjectSourceFileRecord { SourceId = source, FileId = attachment });
        db.Set<MediaJob>().Add(new MediaJob
        {
            Id = Guid.NewGuid(), GameId = game, WorkspaceId = workspaceId, Subject = Owner,
            Operation = "image", Model = "test", Notice = "test", Prompt = words, CreatedAt = Start, ExpiresAt = Start.AddDays(1)
        });
        db.Set<MediaCharge>().Add(new MediaCharge
        {
            Id = Guid.NewGuid(), Workspace = MediaCharge.Hash(workspaceId), Request = MediaCharge.Hash(words), CreatedAt = Start
        });
        db.WorkDraftFiles.Add(new WorkDraftFileRecord
        {
            Id = attachment, GameId = game, Sha256 = new string('d', 64), Bytes = 1, Stored = true
        });
        foreach (var status in new[] { "Uploading", "Pending", "Processing", "Ready" })
        {
            var track = Guid.NewGuid();
            db.AudioAssets.Add(new AudioAsset
            {
                Id = track, GameId = game, Status = status, CreatedAt = Start,
                Format = "wav", CompletedAt = status == "Ready" ? Start : null
            });
            if (status == "Ready")
                db.Set<AudioAssetOrigin>().Add(new AudioAssetOrigin { VersionId = assetVersion, AudioId = track });
        }
        db.Set<BookmarkRecord>().Add(new BookmarkRecord
        {
            Owner = Player, GameId = game, SavedAt = Start
        });
        db.Set<ExhibitionRecord>().Add(new ExhibitionRecord
        {
            Id = Guid.NewGuid(), Owner = Player, CoverId = game, Title = "A collection",
            ItemsJson = System.Text.Json.JsonSerializer.Serialize(new[] { new { Id = game } }), UpdatedAt = Start
        });
        db.Set<ApiKey>().Add(new ApiKey
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, Subject = Owner, Name = "CI", Prefix = "test",
            Hash = Hash(), Scopes = [AgentScopes.Read], CreatedAt = Start, ExpiresAt = Start.AddDays(30)
        });
        db.Downloads.Add(TestDownloads.Of(workspaceId, 10, Start));
        db.WorkspaceRetention.Add(new WorkspaceRetentionRecord { WorkspaceId = workspaceId, PublishingLostAt = Start });
        await db.SaveChangesAsync();
        await PublicationActivity.SeedAsync(db, game, Player, Start);
        return game;
    }

    private static string Hash() => Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()).PadRight(64, '0');

    private static AyrportDbContext Model() => new(new DbContextOptionsBuilder<AyrportDbContext>()
        .UseNpgsql("Host=model-only").Options);
}
