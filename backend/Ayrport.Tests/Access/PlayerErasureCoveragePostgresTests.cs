using Ayrport.Application.Asks;
using Ayrport.Application.Players;
using Ayrport.Application.Sharing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;
using Ayrport.Domain.Media;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Keys;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ayrport.Tests.Access;

/// <summary>
/// Erasing a person (<c>POST /api/me/data/delete</c>, and an account deleted in Accounts) leaves nothing that names them: no row in any table holds their subject,
/// its hash, their per-work player ids, an address verified as theirs or their name, except the reviewed exceptions
/// below. The model guard fails when a new column that can name a person is in none of the lists, so a table added
/// later is either erased (and seeded here) or kept on purpose.
/// </summary>
public sealed class PlayerErasureCoveragePostgresTests
{
    private const string Person = "sub-zed-1";
    private const string PersonName = "Zed Erased";
    private const string Address = "zed@example.com";
    private const string OldAddress = "zed.old@example.com";
    private const string Other = "sub-olive-2";
    private const string Team = "ws_erasure_team";
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    /// <summary>Columns that name a person and are erased (deleted or cleared).</summary>
    private static readonly string[] Erased =
    [
        "WorkSaves.Subject", "WorkSettings.Subject", "WorkNames.Subject", "WorkScores.Subject", "WorkScores.PlayerId",
        "WorkPlayGrants.Subject", "WorkPlayGrants.Email", "WorkLaunches.Subject", "WorkDownloads.Subject", "ArtifactTests.Subject",
        "WorkSocketTickets.Subject", "WorkRooms.Creator", "WorkRoomPlayers.Subject", "WorkRoomMessages.PlayerId",
        "WorkAchievementUnlocks.SubjectHash", "WorkDayPlayers.SubjectHash", "PlayerRecentWorks.Subject",
        "WorkLikes.Subject", "JamVotes.Subject", "AgentKeys.Subject", "PreviewCompletions.Subject", "SeenCards.Subject",
        "WorkComments.AuthorSubject", "WorkComments.Body", "CommentLikes.Subject", "Exhibitions.Owner", "Bookmarks.Owner",
        "SavedCollections.Owner", "WorkShareInvitations.Email", "WorkShareInvitations.InvitedByName",
        "NotificationStates.Subject", "NotificationReads.Subject", "PendingVersions.Subject", "MediaJobs.Subject", "MediaJobs.Prompt", "WorkAsks.Subject"
    ];

    /// <summary>Columns that keep a person's subject on purpose (never a name or an address), and why.</summary>
    private static readonly Dictionary<string, string> Kept = new(StringComparer.Ordinal)
    {
        ["RemixGrants.Grantor"] = "the workspace owner's private rights attestation until withdrawal or erasure",
        ["RemixCopies.Grantor"] = "private license evidence retained with the recipient title to substantiate rights",
        ["RemixCopies.Recipient"] = "the private record of who accepted terms on behalf of the workspace",
        ["DeletedAccounts.Subject"] =
            "a deleted account's subject stays, so a token issued before the deletion is refused (403 account-deleted)",
        ["WorkUploads.CreatedBySubject"] =
            "the workspace's upload history; the processing worker checks the uploader's right when an upload in " +
            "flight finishes. Never shown",
        ["WorkMedia.CreatedBySubject"] = "the workspace's image history. Never shown. A collection's cover goes with its files, in a minute",
        ["WorkShareInvitations.InvitedBySubject"] =
            "invitations they sent stay for their games, without their name. Never shown",
        ["WorkShareInvitations.RespondedBySubject"] =
            "an invitation they withdrew as an editor stays in its game's history; one they answered goes",
        ["WorkspaceAddresses.Subject"] = "the shared worker erases it, after Ayrport's eraser",
        ["PlanEnds.Subject"] = "the shared worker erases it, after Ayrport's eraser"
    };

    /// <summary>Columns whose names look like a person's but hold something else.</summary>
    private static readonly Dictionary<string, string> NotAPerson = new(StringComparer.Ordinal)
    {
        ["WorkspaceAssets.Name"] = "a workspace asset label, removed with its workspace",
        ["AgentKeys.Name"] = "the user-supplied API key label",
        ["WorkMediaRenditions.Name"] = "a rendition's size",
        ["Previews.Name"] = "a preview's ID in the title's file",
        ["Works.Creators"] = "whom the title's file names as its makers. It is the workspace's, and goes with the title",
        ["Profiles.Name"] = "a copy of a public profile in Accounts, which goes when Accounts deletes the profile"
    };

    private static bool CanNameAPerson(string property) =>
        property.Contains("Subject", StringComparison.Ordinal) ||
        property.Contains("Email", StringComparison.Ordinal) || property.EndsWith("Name", StringComparison.Ordinal) ||
        property is "Creator" or "Creators" or "Owner" or "PlayerId" or "Grantor" or "Recipient";

    [Fact]
    public void Every_column_that_can_name_a_person_is_erased_or_kept_for_a_reason()
    {
        using var db = new AyrportDbContext(new DbContextOptionsBuilder<AyrportDbContext>()
            .UseNpgsql("Host=model-only").Options);
        var columns = db.Model.GetEntityTypes()
            .SelectMany(e => e.GetProperties().Select(p => e.GetTableName() + "." + p.Name))
            .ToHashSet(StringComparer.Ordinal);
        var reviewed = Erased.Concat(Kept.Keys).Concat(NotAPerson.Keys).ToList();
        var unreviewed = columns.Where(c => CanNameAPerson(c[(c.IndexOf('.') + 1)..]) && !reviewed.Contains(c))
            .Order().ToList();
        Assert.True(unreviewed.Count == 0,
            "Erase these columns with a person's data (PlayerDataEraser) and seed them here, or list them as kept " +
            "with a reason: " + string.Join(", ", unreviewed));
        var stale = reviewed.Where(c => !columns.Contains(c)).ToList();
        Assert.True(stale.Count == 0, "No longer in the model: " + string.Join(", ", stale));
        Assert.Equal(reviewed.Count, reviewed.Distinct().Count());
    }

    [PostgresFact]
    public async Task An_erased_person_leaves_no_trace_but_the_reviewed_exceptions()
    {
        var server = PostgresFactAttribute.ServerConnectionString;
        await using var database = await TemporaryDatabase.CreateAsync(server);
        var options = new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(database.ConnectionString).Options;
        await using (var db = new AyrportDbContext(options))
            await db.Database.MigrateAsync();
        var work = Guid.NewGuid();
        await using (var db = new AyrportDbContext(options))
            await SeedAsync(db, work);

        string[] traces = [Person, PlayStatsStore.SubjectHash(Person), WorkPlayerIds.For(work, Person),
            Address, OldAddress, PersonName];
        await using (var db = new AyrportDbContext(options))
        {
            var seeded = await TracesAsync(db, traces);
            var unseeded = Erased.Where(c => !seeded.ContainsKey(c)).ToList();
            Assert.True(unseeded.Count == 0, "Seed the person into: " + string.Join(", ", unseeded));
        }

        // As for a person whose account is gone.
        await using (var db = new AyrportDbContext(options))
            await new PlayerDataEraser(db).EraseAsync(new PlayerDataScope(Person, VerifiedEmail: null));

        await using (var db = new AyrportDbContext(options))
        {
            var left = await TracesAsync(db, traces);
            var unexpected = left.Keys.Where(c => !Kept.ContainsKey(c)).Order().ToList();
            Assert.True(unexpected.Count == 0, "Still naming the erased person: " + string.Join(", ", unexpected));
            // The pending invitation to an address only their share recorded went too, and so did the one they
            // accepted; the one they withdrew as an editor stays.
            Assert.Equal(new[] { "someone@example.com", "withdrawn@example.com" }, await db.WorkShareInvitations
                .Where(i => i.Email != "olive@example.com").OrderBy(i => i.Email).Select(i => i.Email).ToListAsync());
            // The cover of their collection waits for the cleanup worker, and the workspace's pictures stay.
            Assert.Equal([WorkMediaKind.Cover], await db.WorkMedia.Where(m => m.DeletedAt != null).Select(m => m.Kind).ToListAsync());
            // Everyone else's data stays.
            Assert.Equal(Other, (await db.Set<ExhibitionRecord>().SingleAsync()).Owner);
            Assert.Equal(Other, (await db.ArtifactTests.SingleAsync()).Subject);
            Assert.Equal(1, await db.WorkSaves.CountAsync(s => s.Subject == Other));
            Assert.Equal(1, await db.WorkPlayGrants.CountAsync(g => g.Subject == Other));
            Assert.Equal(1, await db.WorkLikes.CountAsync(l => l.Subject == Other));
            Assert.Equal(1, await db.WorkScores.CountAsync(s => s.Subject == Other));
            Assert.Equal(1, await db.WorkSettings.CountAsync(s => s.Subject == Other));
            Assert.Equal(1, await db.WorkAchievementUnlocks.CountAsync());
            Assert.True((await db.WorkNames.SingleAsync()) is { Subject: Other, Shown: true });
            Assert.Equal(1, await db.WorkShareInvitations.CountAsync(i => i.Email == "olive@example.com"));
            Assert.Equal(1, await db.WorkRoomPlayers.CountAsync(p => p.Subject == Other));
            Assert.Null((await db.Works.AsNoTracking().SingleAsync(g => g.Id == work)).RetiredAt);
        }
    }

    /// <summary>
    /// For each text column, how many rows hold one of <paramref name="values"/>, keyed <c>Table.Property</c>.
    /// </summary>
    private static async Task<Dictionary<string, long>> TracesAsync(AyrportDbContext db, string[] values)
    {
        var hits = new Dictionary<string, long>(StringComparer.Ordinal);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync();
        foreach (var entity in db.Model.GetEntityTypes())
            foreach (var property in entity.GetProperties().Where(p => p.ClrType == typeof(string)))
            {
                var type = property.GetColumnType();
                if (type != "text" && !type.StartsWith("character varying", StringComparison.Ordinal))
                    continue;
                var sql = $"SELECT count(*) FROM \"{entity.GetTableName()}\" " +
                    $"WHERE \"{property.GetColumnName()}\" = ANY(@values)";
                await using var command = new NpgsqlCommand(sql, connection);
                command.Parameters.AddWithValue("values", values);
                var count = (long)(await command.ExecuteScalarAsync())!;
                if (count > 0)
                    hits[entity.GetTableName() + "." + property.Name] = count;
            }
        return hits;
    }

    /// <summary>
    /// The person and another player across a team's public work: the person's data in every erased
    /// column, and rows that keep their subject on purpose.
    /// </summary>
    private static async Task SeedAsync(AyrportDbContext db, Guid work)
    {
        var release = Guid.NewGuid();
        var room = Guid.NewGuid();
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        db.Works.Add(new WorkRecord
        {
            Id = work, WorkspaceId = Team, Slug = "erasure-game", Title = "Erasure", Description = "A game",
            Audience = WorkAudience.Public, IsPublished = true, ActiveReleaseId = release, CreatedAt = Now,
            UpdatedAt = Now
        });
        db.Set<MediaJob>().Add(new MediaJob
        {
            Id = Guid.NewGuid(), Subject = Person, WorkId = work, WorkspaceId = Team, Prompt = PersonName,
            Model = "test", Notice = "test", Operation = "image", CreatedAt = Now, ExpiresAt = Now.AddMinutes(5)
        });
        db.WorkAsks.Add(new WorkAskRecord
        {
            Id = Guid.NewGuid(), WorkId = work, Subject = Person, Kind = AskKind.Plan, State = AskState.Ready, Brief = "A shore", Model = "test", CreatedAt = Now
        });
        db.Jams.Add(new JamRecord { Id = work, Title = "Jam", Theme = "Light", Description = "" });
        db.JamEntries.Add(new JamEntryRecord { JamId = work, WorkId = work, WorkspaceId = Team, EnteredAt = Now });
        db.WorkReleases.Add(TestVersions.Release(work, id: release, at: Now));
        foreach (var subject in new[] { Person, Other })
        {
            db.ArtifactTests.Add(new ArtifactTestRecord
            {
                Id = Guid.NewGuid(), WorkId = work, WorkspaceId = Team, Subject = subject,
                Revision = Guid.NewGuid(), TicketHash = Hash(), SessionHash = Hash(), ExpiresAt = Now.AddMinutes(15)
            });
            db.WorkSaves.Add(new WorkSaveRecord
            {
                WorkId = work, Subject = subject, Slot = "main", DataJson = "{}", Revision = 1, SavedBy = "1.0.0",
                UpdatedAt = Now
            });
            db.WorkSettings.Add(new WorkSettingsRecord { WorkId = work, Subject = subject, DataJson = "{}", UpdatedAt = Now });
            db.WorkNames.Add(new WorkNameRecord { WorkId = work, Subject = subject, Shown = true });
            db.WorkAchievementUnlocks.Add(new WorkAchievementUnlockRecord
            {
                WorkId = work, SubjectHash = PlayStatsStore.SubjectHash(subject), Achievement = "first", UnlockedAt = Now
            });
            db.WorkScores.Add(new WorkScoreRecord
            {
                WorkId = work, Board = "main", Subject = subject, PlayerId = WorkPlayerIds.For(work, subject),
                Score = 1, UpdatedAt = Now
            });
            db.WorkLikes.Add(new WorkLikeRecord { WorkId = work, Subject = subject, CreatedAt = Now });
            db.JamVotes.Add(new JamVoteRecord { JamId = work, WorkId = work, Subject = subject, VotedAt = Now });
            db.WorkRoomPlayers.Add(new WorkRoomPlayerRecord { RoomId = room, Subject = subject, SeenAt = Now });
            db.NotificationStates.Add(new NotificationStateRecord { Subject = subject, SeenAt = Now, ReadUpTo = Now });
            db.NotificationReads.Add(new NotificationReadRecord { Subject = subject, ItemId = work, ReadAt = Now });
        }
        // As a maker, they tried this version too.
        db.WorkScores.Add(new WorkScoreRecord
        {
            WorkId = work, Test = true, Board = "main", Subject = Person, PlayerId = WorkPlayerIds.For(work, Person), Score = 9,
            UpdatedAt = Now
        });
        db.WorkAchievementUnlocks.Add(new WorkAchievementUnlockRecord
        {
            WorkId = work, Test = true, SubjectHash = PlayStatsStore.SubjectHash(Person), Achievement = "first", UnlockedAt = Now
        });
        db.WorkPlayGrants.AddRange(
            new WorkPlayGrantRecord { Id = Guid.NewGuid(), WorkId = work, Subject = Person, Email = OldAddress },
            new WorkPlayGrantRecord
            {
                Id = Guid.NewGuid(), WorkId = work, Subject = Other, Email = "olive@example.com"
            });
        db.WorkLaunches.Add(new WorkLaunchRecord
        {
            Id = Guid.NewGuid(), WorkId = work, ReleaseId = release, Subject = Person, TicketHash = Hash('3'),
            TicketExpiresAt = Now.AddMinutes(1)
        });
        db.WorkDownloads.Add(new WorkDownloadRecord
        {
            TokenHash = Hash('2'), WorkId = work, ReleaseId = release, Subject = Person, ExpiresAt = Now.AddMinutes(5)
        });
        db.PendingVersions.Add(new PendingVersionRecord
        {
            Id = Guid.NewGuid(), WorkId = work, Subject = Person, PlanJson = "{}", LinkHash = Hash('5')
        });
        db.WorkRooms.Add(new WorkRoomRecord
        {
            Id = room, WorkId = work, Creator = Person, ExpiresAt = Now.AddHours(2)
        });
        db.WorkRoomMessages.Add(new WorkRoomMessageRecord
        {
            RoomId = room, Sequence = 1, PlayerId = WorkPlayerIds.For(work, Person), RequestId = "m1", DataJson = "{}"
        });
        db.WorkSocketTickets.Add(new WorkSocketTicketRecord
        {
            Hash = Hash('4'), WorkId = work, RoomId = room, Subject = Person, ExpiresAt = Now.AddMinutes(1)
        });
        db.WorkDayPlayers.Add(new WorkDayPlayerRecord
        {
            WorkId = work, Day = today, SubjectHash = PlayStatsStore.SubjectHash(Person)
        });
        db.PlayerRecentWorks.Add(new PlayerRecentWorkRecord
        {
            Subject = Person, WorkId = work, LastPlayedAt = Now, Plays = 1
        });
        db.SeenCards.Add(new SeenCardRecord { Subject = Person, CardId = work, WorkId = work, SeenAt = Now });
        db.Set<ApiKey>().Add(new ApiKey
        {
            Id = Guid.NewGuid(), WorkspaceId = Team, Name = "Dashboard", Prefix = "test", Hash = Hash('7'),
            Scopes = ["ayrport.read"], Subject = Person, CreatedAt = Now, ExpiresAt = Now.AddDays(30)
        });
        var (own, shared) = (Guid.NewGuid(), Guid.NewGuid());
        db.Set<ExhibitionRecord>().Add(new ExhibitionRecord { Id = own, Owner = Person, Title = "Quiet games", UpdatedAt = Now });
        db.Set<ExhibitionRecord>().Add(new ExhibitionRecord { Id = shared, Owner = Other, Title = "Loud games", UpdatedAt = Now });
        db.Set<SavedCollectionRecord>().Add(new SavedCollectionRecord { Owner = Person, CollectionId = shared, SavedAt = Now });
        db.WorkMedia.Add(new WorkMediaRecord
        {
            Id = Guid.NewGuid(), CollectionId = own, Kind = WorkMediaKind.Cover, AltText = "", Status = WorkMediaStatus.Ready,
            SourceFormat = ImageFormat.Png, SourceSha256 = Hash('8'), CreatedBySubject = Person, CreatedAt = Now
        });
        db.Set<BookmarkRecord>().Add(new BookmarkRecord { Owner = Person, WorkId = work, SavedAt = Now });
        // Share invitations: pending to an address only their people share recorded (Accounts' feed has
        // none), one they accepted, one they sent as an editor and one they withdrew, and one for someone else.
        foreach (var (email, status, invitedBy, respondedBy) in new[]
                 {
                     (OldAddress, InvitationStatus.Pending, Other, (string?)null),
                     (Address, InvitationStatus.Accepted, Other, Person),
                     ("someone@example.com", InvitationStatus.Pending, Person, null),
                     ("withdrawn@example.com", InvitationStatus.Revoked, Other, Person),
                     ("olive@example.com", InvitationStatus.Accepted, Person, Other)
                 })
            db.WorkShareInvitations.Add(new WorkShareInvitationRecord
            {
                Id = Guid.NewGuid(), WorkId = work, Email = email, Status = status, TokenHash = Hash(),
                InvitedBySubject = invitedBy, InvitedByName = invitedBy == Person ? PersonName : "Olive",
                CreatedAt = Now, ExpiresAt = Now.AddDays(7), RespondedBySubject = respondedBy,
                RespondedAt = respondedBy is null ? null : Now
            });
        // The workspace keeps the uploader's subject.
        db.WorkUploads.Add(new WorkUploadRecord
        {
            Id = Guid.NewGuid(), WorkId = work, WorkspaceId = Team, CreatedBySubject = Person,
            Status = WorkUploadStatus.Ready, ArchiveSha256 = Hash('6'), ArchivePath = "uploads/erasure",
            CreatedAt = Now, FinishedAt = Now, ReleaseId = release
        });
        db.WorkMedia.Add(new WorkMediaRecord
        {
            Id = Guid.NewGuid(), WorkId = work, Kind = WorkMediaKind.Logo, AltText = "Logo",
            Status = WorkMediaStatus.Ready, SourceFormat = ImageFormat.Png, SourceSha256 = Hash('7'),
            CreatedBySubject = Person, CreatedAt = Now
        });
        db.Set<DeletedAccount>().Add(new DeletedAccount { Subject = Person, EventId = 1, DeletedAt = Now, RecordedAt = Now });
        await db.SaveChangesAsync();
        await PublicationActivity.SeedAsync(db, work, Person, Now);
    }

    private static string Hash(char c) => new(c, 64);

    private static string Hash() => Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()).PadRight(64, '0');
}
