using System.Data;
using Ayrport.Application.Common;
using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Ayrport.Domain.Access;

namespace Ayrport.Tests.TestSupport;

public sealed class EditableGame(string workspaceId, GameAudience audience = GameAudience.Private) : IEditableGame
{
    public string Kind { get; init; } = PublicationKinds.Game;
    public WorkMetadata? Work { get; set; }
    public string? RemixCredit { get; init; }
    public bool HasRemixGrant { get; init; }
    public ContentRating Rating { get; set; } = ContentRating.Everyone;
    public string SupportUrl { get; set; } = "";
    public string Color { get; set; } = "";
    public Guid Id { get; init; } = Guid.NewGuid();
    public string WorkspaceId { get; init; } = workspaceId;
    public string Slug { get; init; } = "a-game";
    public string Title { get; set; } = "A game";
    public string Description { get; set; } = "About a game.";
    public GameAudience Audience { get; set; } = audience;
    public string? CreatorProduct { get; set; }
    public bool CreatorSale { get; set; }
    public bool CreatorTips { get; set; }
    public long CreatorPrice { get; set; }
    public bool IsPublished { get; set; }
    public bool IsHidden { get; set; }
    public Guid? ActiveReleaseId { get; set; }
    public int MetadataRevision { get; set; } = 1;
    public DateTimeOffset UpdatedAt { get; set; }
    public string[] Labels { get; set; } = [];
    public string Controls { get; set; } = "";
    public string[] InputDevices { get; set; } = [];
    public string[] Tags { get; set; } = [];
    public bool MobileFriendly { get; set; }
    public string DisplayMode { get; set; } = GameDisplayModes.Wide;
    public DateTimeOffset? FirstPublishedAt { get; set; }

    public DateTimeOffset? PublishedAt { get; set; }
    public int LiveMetadataRevision { get; set; } = 1;
    public string? AchievementsJson { get; set; }
    public string? LiveAchievementsJson { get; set; }
}

/// <summary>
/// <see cref="IGameLiveDetails"/> for handler tests: puts a game's current revision live (in <see cref="Games"/>, when
/// it has the game) and records each call.
/// </summary>
public sealed class FakeLiveDetails(FakeStudioGames? games = null) : IGameLiveDetails
{
    public List<Guid> WentLive { get; } = [];

    public Task GoLiveAsync(Guid gameId, CancellationToken ct = default)
    {
        WentLive.Add(gameId);
        if (games?.Games.GetValueOrDefault(gameId) is { } game)
            game.LiveMetadataRevision = game.MetadataRevision;
        return Task.CompletedTask;
    }
}

/// <summary>
/// <see cref="IWorkspaceDirectory"/> for handler tests: each workspace as everyone sees it (none until
/// <see cref="With"/> adds it).
/// </summary>
public sealed class FakeWorkspaceDirectory : IWorkspaceDirectory
{
    private readonly Dictionary<string, WorkspaceView> workspaces = new();

    public FakeWorkspaceDirectory With(string workspaceId, string name, string kind = "Team")
    {
        workspaces[workspaceId] = new WorkspaceView(workspaceId, workspaceId, name, kind, "Owner", true, null);
        return this;
    }

    public Task<WorkspaceView?> FindAsync(string subject, string workspaceId, CancellationToken ct = default) =>
        Task.FromResult(workspaces.GetValueOrDefault(workspaceId));

    public Task<IReadOnlyList<WorkspaceView>> ListAsync(string subject, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<WorkspaceView>>([.. workspaces.Values]);
}

public sealed class EditableRelease(Guid gameId, bool validated = true) : IEditableRelease
{
    public string? ArtifactJson { get; init; } = Ayrport.Application.Works.ArtifactOutput.DefaultManifest;
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid GameId { get; } = gameId;
    public string Sha256 { get; init; } = new('a', 64);
    public DateTimeOffset CreatedAt { get; init; }
    public bool IsValidated { get; set; } = validated;
    public DateTimeOffset? InactiveSince { get; set; }
    public string? Version { get; set; }
    public string? Notes { get; set; }
}

public sealed class FakeStudioGames : IStudioGameStore
{
    public Dictionary<Guid, EditableGame> Games { get; } = new();
    public int Published { get; set; }
    public List<string> QuotaLocks { get; } = [];
    public List<bool> Finds { get; } = [];

    public EditableGame Add(EditableGame game)
    {
        Games[game.Id] = game;
        return game;
    }

    public Task<IEditableGame?> FindAsync(Guid gameId, bool edit, CancellationToken ct = default)
    {
        Finds.Add(edit);
        return Task.FromResult<IEditableGame?>(Games.GetValueOrDefault(gameId));
    }

    public Task<int> CountPublishedUnderQuotaLockAsync(string workspaceId, CancellationToken ct = default)
    {
        QuotaLocks.Add(workspaceId);
        return Task.FromResult(Published);
    }

    public void Touch(IEditableGame game, DateTimeOffset now) => game.UpdatedAt = now;
}

/// <summary>Counts saves and transactions; answers each save (and commit) with the next queued result.</summary>
public sealed class FakeUnitOfWork : IUnitOfWork
{
    public Queue<SaveResult> Saves { get; } = new();
    public Queue<SaveResult> Commits { get; } = new();
    public List<SaveConflict> Handled { get; } = [];
    public List<IsolationLevel> Transactions { get; } = [];
    public int Committed { get; private set; }
    public int Saved { get; private set; }

    /// <summary>A failure the next save throws, as a database error would.</summary>
    public Exception? Failure { get; set; }

    public Task<SaveResult> SaveAsync(SaveConflict handled, CancellationToken ct = default)
    {
        Handled.Add(handled);
        if (Failure is { } failure)
            throw failure;
        var result = Saves.Count > 0 ? Saves.Dequeue() : SaveResult.Saved;
        if (result.IsSaved)
            Saved++;
        return Task.FromResult(result);
    }

    public Task<IUnitOfWorkTransaction> BeginAsync(IsolationLevel isolation, CancellationToken ct = default)
    {
        Transactions.Add(isolation);
        return Task.FromResult<IUnitOfWorkTransaction>(new Transaction(this));
    }

    private sealed class Transaction(FakeUnitOfWork owner) : IUnitOfWorkTransaction
    {
        public Task<SaveResult> CommitAsync(SaveConflict handled, CancellationToken ct = default)
        {
            var result = owner.Commits.Count > 0 ? owner.Commits.Dequeue() : SaveResult.Saved;
            if (result.IsSaved)
                owner.Committed++;
            return Task.FromResult(result);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

public sealed class FakeReleases : IGameReleaseStore
{
    public List<EditableRelease> Releases { get; } = [];
    public List<(Guid Game, Guid Release)> Claims { get; } = [];
    public List<(Guid Release, DateTimeOffset At)> Deactivations { get; } = [];

    /// <summary>The next claims find the release removed.</summary>
    public bool ClaimsFail { get; set; }
    public Task<bool> BindApprovedPreviewsAsync(Guid gameId, Guid releaseId, DateTimeOffset now, CancellationToken ct) =>
        Task.FromResult(!ClaimsFail);
    public Dictionary<Guid, long> Sizes { get; } = new();

    public Task<IEditableRelease?> FindReleaseAsync(Guid gameId, Guid releaseId, bool validatedOnly, bool edit,
        CancellationToken ct = default) =>
        Task.FromResult<IEditableRelease?>(Releases.SingleOrDefault(r =>
            r.Id == releaseId && r.GameId == gameId && (!validatedOnly || r.IsValidated)));

    public Task<IReadOnlyList<IEditableRelease>> ListValidatedReleasesAsync(Guid gameId,
        CancellationToken ct = default, int offset = 0, int limit = int.MaxValue) =>
        Task.FromResult<IReadOnlyList<IEditableRelease>>(Releases.Where(r => r.GameId == gameId && r.IsValidated)
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id).Skip(offset).Take(limit).ToList());

    public Task<IReadOnlyDictionary<Guid, long>> ReleaseSizesAsync(IReadOnlyCollection<Guid> releaseIds,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, long>>(Sizes.Where(s => releaseIds.Contains(s.Key))
            .ToDictionary(s => s.Key, s => s.Value));

    public Task<bool> ClaimReleaseAsync(Guid gameId, Guid releaseId, CancellationToken ct = default)
    {
        Claims.Add((gameId, releaseId));
        return Task.FromResult(!ClaimsFail);
    }

    public Task DeactivateAsync(Guid releaseId, DateTimeOffset now, CancellationToken ct = default)
    {
        Deactivations.Add((releaseId, now));
        return Task.CompletedTask;
    }
}
