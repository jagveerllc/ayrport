using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Downloads;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public sealed class AyrportDbContext(DbContextOptions<AyrportDbContext> options) : DbContext(options)
{
    public DbSet<PreviewRecord> Previews => Set<PreviewRecord>();
    public DbSet<PreviewRevisionRecord> PreviewRevisions => Set<PreviewRevisionRecord>();
    public DbSet<PreviewLaunchRecord> PreviewLaunches => Set<PreviewLaunchRecord>();
    public DbSet<PreviewCompletionRecord> PreviewCompletions => Set<PreviewCompletionRecord>();
    public DbSet<SeenCardRecord> SeenCards => Set<SeenCardRecord>();
    public DbSet<WorkRecord> Works => Set<WorkRecord>();
    public DbSet<RemixGrant> RemixGrants => Set<RemixGrant>();
    public DbSet<RemixCopy> RemixCopies => Set<RemixCopy>();
    public DbSet<FeatureReceipt> FeatureReceipts => Set<FeatureReceipt>();
    public DbSet<WorkReleaseRecord> WorkReleases => Set<WorkReleaseRecord>();
    public DbSet<ReleaseFileRecord> ReleaseFiles => Set<ReleaseFileRecord>();
    public DbSet<WorkUploadRecord> WorkUploads => Set<WorkUploadRecord>();
    public DbSet<WorkPlayGrantRecord> WorkPlayGrants => Set<WorkPlayGrantRecord>();
    public DbSet<WorkShareInvitationRecord> WorkShareInvitations => Set<WorkShareInvitationRecord>();
    public DbSet<WorkSaveRecord> WorkSaves => Set<WorkSaveRecord>();
    public DbSet<WorkSaveMutationRecord> WorkSaveMutations => Set<WorkSaveMutationRecord>();
    public DbSet<DownloadUsage> Downloads => Set<DownloadUsage>();
    public DbSet<ArtifactTestRecord> ArtifactTests => Set<ArtifactTestRecord>();
    public DbSet<WorkLaunchRecord> WorkLaunches => Set<WorkLaunchRecord>();
    public DbSet<DeletedAccount> DeletedAccounts => Set<DeletedAccount>();
    public DbSet<RetentionPolicyRecord> RetentionPolicies => Set<RetentionPolicyRecord>();
    public DbSet<WorkspaceRetentionRecord> WorkspaceRetention => Set<WorkspaceRetentionRecord>();
    public DbSet<AiCallDay> AiCallDays => Set<AiCallDay>();

    public DbSet<WorkBoardRecord> WorkBoards => Set<WorkBoardRecord>();
    public DbSet<WorkScoreRecord> WorkScores => Set<WorkScoreRecord>();
    public DbSet<WorkAchievementUnlockRecord> WorkAchievementUnlocks => Set<WorkAchievementUnlockRecord>();
    public DbSet<WorkRoomRecord> WorkRooms => Set<WorkRoomRecord>();
    public DbSet<WorkRoomPlayerRecord> WorkRoomPlayers => Set<WorkRoomPlayerRecord>();
    public DbSet<WorkRoomMessageRecord> WorkRoomMessages => Set<WorkRoomMessageRecord>();
    public DbSet<WorkSocketTicketRecord> WorkSocketTickets => Set<WorkSocketTicketRecord>();
    public DbSet<WorkPreferencesRecord> WorkPreferences => Set<WorkPreferencesRecord>();
    public DbSet<PendingVersionRecord> PendingVersions => Set<PendingVersionRecord>();
    public DbSet<ReleaseRevisionRecord> ReleaseRevisions => Set<ReleaseRevisionRecord>();
    public DbSet<ProjectSourceRecord> ProjectSources => Set<ProjectSourceRecord>();
    public DbSet<ProjectSourceFileRecord> ProjectSourceFiles => Set<ProjectSourceFileRecord>();
    public DbSet<WorkspaceAsset> WorkspaceAssets => Set<WorkspaceAsset>();
    public DbSet<WorkspaceBlob> WorkspaceBlobs => Set<WorkspaceBlob>();
    public DbSet<WorkDraftRecord> WorkDrafts => Set<WorkDraftRecord>();
    public DbSet<WorkDraftFileRecord> WorkDraftFiles => Set<WorkDraftFileRecord>();
    public DbSet<WorkMediaRecord> WorkMedia => Set<WorkMediaRecord>();
    public DbSet<WorkMediaRenditionRecord> WorkMediaRenditions => Set<WorkMediaRenditionRecord>();
    public DbSet<WorkPlayDayRecord> WorkPlayDays => Set<WorkPlayDayRecord>();
    public DbSet<WorkDayPlayerRecord> WorkDayPlayers => Set<WorkDayPlayerRecord>();
    public DbSet<PlayerRecentWorkRecord> PlayerRecentWorks => Set<PlayerRecentWorkRecord>();
    public DbSet<WorkPlayRecord> WorkPlays => Set<WorkPlayRecord>();
    public DbSet<WorkErrorRecord> WorkErrors => Set<WorkErrorRecord>();
    public DbSet<NamedPlayerRecord> NamedPlayers => Set<NamedPlayerRecord>();
    public DbSet<NotificationStateRecord> NotificationStates => Set<NotificationStateRecord>();
    public DbSet<NotificationReadRecord> NotificationReads => Set<NotificationReadRecord>();
    public DbSet<WorkLikeRecord> WorkLikes => Set<WorkLikeRecord>();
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

    /// <summary>A new work's players see its details as it was created.</summary>
    private void GoLiveOnCreation()
    {
        foreach (var entry in ChangeTracker.Entries<WorkRecord>())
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
        PreviewModel.Configure(model);
        PreviewLaunchModel.Configure(model);
        DiscussionModel.Configure(model);
        WorkModel.Configure(model, Database.IsRelational());
        RemixGrant.Configure(model);
        ReleaseModel.Configure(model);
        WorkspaceAsset.Configure(model);
        DeliveryModel.Configure(model);
        PlayerModel.Configure(model);
        JamModel.Configure(model);
        WorkServicesModel.Configure(model);
        AccessModel.Configure(model);
        OperationsModel.Configure(model);
    }
}
