using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Downloads;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class AyrportDbContext(DbContextOptions<AyrportDbContext> options) : DbContext(options)
{
    public DbSet<GameletRecord> Gamelets => Set<GameletRecord>();
    public DbSet<GameletRevisionRecord> GameletRevisions => Set<GameletRevisionRecord>();
    public DbSet<GameletLaunchRecord> GameletLaunches => Set<GameletLaunchRecord>();
    public DbSet<GameletCompletionRecord> GameletCompletions => Set<GameletCompletionRecord>();
    public DbSet<SeenCardRecord> SeenCards => Set<SeenCardRecord>();
    public DbSet<GameRecord> Games => Set<GameRecord>();
    public DbSet<RemixGrant> RemixGrants => Set<RemixGrant>();
    public DbSet<RemixCopy> RemixCopies => Set<RemixCopy>();
    public DbSet<FeatureReceipt> FeatureReceipts => Set<FeatureReceipt>();
    public DbSet<GameReleaseRecord> GameReleases => Set<GameReleaseRecord>();
    public DbSet<ReleaseFileRecord> ReleaseFiles => Set<ReleaseFileRecord>();
    public DbSet<GameUploadRecord> GameUploads => Set<GameUploadRecord>();
    public DbSet<GamePlayGrantRecord> GamePlayGrants => Set<GamePlayGrantRecord>();
    public DbSet<GameShareInvitationRecord> GameShareInvitations => Set<GameShareInvitationRecord>();
    public DbSet<GameSaveRecord> GameSaves => Set<GameSaveRecord>();
    public DbSet<GameSaveMutationRecord> GameSaveMutations => Set<GameSaveMutationRecord>();
    public DbSet<DownloadUsage> Downloads => Set<DownloadUsage>();
    public DbSet<ArtifactTestRecord> ArtifactTests => Set<ArtifactTestRecord>();
    public DbSet<GameLaunchRecord> GameLaunches => Set<GameLaunchRecord>();
    public DbSet<DeletedAccount> DeletedAccounts => Set<DeletedAccount>();
    public DbSet<RetentionPolicyRecord> RetentionPolicies => Set<RetentionPolicyRecord>();
    public DbSet<WorkspaceRetentionRecord> WorkspaceRetention => Set<WorkspaceRetentionRecord>();
    public DbSet<AiCallDay> AiCallDays => Set<AiCallDay>();

    public DbSet<GameBoardRecord> GameBoards => Set<GameBoardRecord>();
    public DbSet<GameScoreRecord> GameScores => Set<GameScoreRecord>();
    public DbSet<GameAchievementUnlockRecord> GameAchievementUnlocks => Set<GameAchievementUnlockRecord>();
    public DbSet<GameRoomRecord> GameRooms => Set<GameRoomRecord>();
    public DbSet<GameRoomPlayerRecord> GameRoomPlayers => Set<GameRoomPlayerRecord>();
    public DbSet<GameRoomMessageRecord> GameRoomMessages => Set<GameRoomMessageRecord>();
    public DbSet<GameSocketTicketRecord> GameSocketTickets => Set<GameSocketTicketRecord>();
    public DbSet<GamePreferencesRecord> GamePreferences => Set<GamePreferencesRecord>();
    public DbSet<AudioAsset> AudioAssets => Set<AudioAsset>();
    public DbSet<PendingWorkRecord> PendingWorks => Set<PendingWorkRecord>();
    public DbSet<ReleaseRevisionRecord> ReleaseRevisions => Set<ReleaseRevisionRecord>();
    public DbSet<ProjectSourceRecord> ProjectSources => Set<ProjectSourceRecord>();
    public DbSet<ProjectSourceFileRecord> ProjectSourceFiles => Set<ProjectSourceFileRecord>();
    public DbSet<WorkspaceAsset> WorkspaceAssets => Set<WorkspaceAsset>();
    public DbSet<WorkspaceBlob> WorkspaceBlobs => Set<WorkspaceBlob>();
    public DbSet<WorkDraftRecord> WorkDrafts => Set<WorkDraftRecord>();
    public DbSet<WorkDraftFileRecord> WorkDraftFiles => Set<WorkDraftFileRecord>();
    public DbSet<GameMediaRecord> GameMedia => Set<GameMediaRecord>();
    public DbSet<GameMediaRenditionRecord> GameMediaRenditions => Set<GameMediaRenditionRecord>();
    public DbSet<GamePlayDayRecord> GamePlayDays => Set<GamePlayDayRecord>();
    public DbSet<GameDayPlayerRecord> GameDayPlayers => Set<GameDayPlayerRecord>();
    public DbSet<PlayerRecentGameRecord> PlayerRecentGames => Set<PlayerRecentGameRecord>();
    public DbSet<GamePlayRecord> GamePlays => Set<GamePlayRecord>();
    public DbSet<GameErrorRecord> GameErrors => Set<GameErrorRecord>();
    public DbSet<NamedPlayerRecord> NamedPlayers => Set<NamedPlayerRecord>();
    public DbSet<NotificationStateRecord> NotificationStates => Set<NotificationStateRecord>();
    public DbSet<NotificationReadRecord> NotificationReads => Set<NotificationReadRecord>();
    public DbSet<GameLikeRecord> GameLikes => Set<GameLikeRecord>();
    public DbSet<JamRecord> Jams => Set<JamRecord>();
    public DbSet<JamEntryRecord> JamEntries => Set<JamEntryRecord>();
    public DbSet<JamVoteRecord> JamVotes => Set<JamVoteRecord>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GoLiveOnCreation();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        GoLiveOnCreation();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>A new game's players see its details as it was created.</summary>
    private void GoLiveOnCreation()
    {
        foreach (var entry in ChangeTracker.Entries<GameRecord>())
        {
            if (entry.State == EntityState.Added && entry.Entity.LiveTitle.Length == 0)
                entry.Entity.GoLive();
        }
    }

    /// <summary>One class per area configures its tables.</summary>
    protected override void OnModelCreating(ModelBuilder model)
    {
        // The catalog's search compares words for typing mistakes. A database's owner may add this extension.
        model.HasPostgresExtension("pg_trgm");
        GameletModel.Configure(model);
        GameletLaunchModel.Configure(model);
        DiscussionModel.Configure(model);
        GameModel.Configure(model, Database.IsRelational());
        RemixGrant.Configure(model);
        ReleaseModel.Configure(model);
        WorkspaceAsset.Configure(model);
        DeliveryModel.Configure(model);
        PlayerModel.Configure(model);
        JamModel.Configure(model);
        GameServicesModel.Configure(model);
        AccessModel.Configure(model);
        OperationsModel.Configure(model);
    }
}
