using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;

namespace Ayrport.Tests.TestSupport;

/// <summary>Games by id, for handler tests; the catalog's candidates are every public published game.</summary>
public sealed class FakeGames : IGameRepository
{
    private readonly Dictionary<Guid, GameDetails> games = new();

    public Func<CancellationToken, Task>? BeforeCatalog { get; set; }
    public int Reads { get; private set; }

    public FakeGames With(GameSnapshot game, string title = "A game", IReadOnlyList<string>? labels = null)
    {
        games[game.Id] = new GameDetails(game, "a-game", title, "About a game.", labels);
        return this;
    }

    /// <summary>The games <see cref="GetAsync"/> was asked for with their current details (previews).</summary>
    public List<Guid> CurrentReads { get; } = [];

    public Task<GameDetails?> GetAsync(Guid gameId, CancellationToken cancellationToken = default,
        bool current = false)
    {
        Reads++;
        if (current)
            CurrentReads.Add(gameId);
        return Task.FromResult(games.GetValueOrDefault(gameId));
    }

    /// <summary>Each game's active release notes (<see cref="GetActiveReleaseNotesAsync"/>).</summary>
    public Dictionary<Guid, GameReleaseNotes> Releases { get; } = [];

    public Task<GameReleaseNotes?> GetActiveReleaseNotesAsync(Guid gameId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Releases.GetValueOrDefault(gameId));

    /// <summary>The order of the last catalog read.</summary>
    public CatalogOrder? LastOrder { get; private set; }

    public async Task<IReadOnlyList<CatalogCandidate>> ListCatalogCandidatesAsync(string? viewer, CatalogOrder order,
        CatalogCursor? after, int take, CatalogSearch? search = null, CancellationToken cancellationToken = default)
    {
        LastOrder = order;
        if (BeforeCatalog is not null)
            await BeforeCatalog(cancellationToken);
        return after is not null ? [] : games.Values
            .Where(g => g.Access is { IsPublished: true, Audience: GameAudience.Public })
            .Where(g => search?.Labels is null || search.Labels.All(filter => Has(g, filter)))
            .Where(g => search?.MobileFriendly != true || g.MobileFriendly)
            .Where(g => search?.Category is not { } category || g.Artifact?.Categories.Contains(category) == true)
            .Where(g => search?.Similar is null || g.Access.Id != search.Similar.GameId && Has(g, search.Similar.Label))
            .Where(g => search is null || search.Words.All(word =>
                g.Title.Contains(search.Close ? word[..3] : word, StringComparison.OrdinalIgnoreCase) ||
                g.Description.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .Select(g => new CatalogCandidate(g, new CatalogCursor(0, DateTimeOffset.UnixEpoch, g.Access.Id)))
            .Take(take).ToList();

        static bool Has(GameDetails game, LabelFilter filter) =>
            (game.Labels ?? []).Intersect(filter.Labels).Any() != filter.Without;
    }
}

/// <summary>Likes and counts in memory: <see cref="Plays"/> per game, likes as (game, subject) pairs.</summary>
public sealed class FakeGameLikes : IGameLikes
{
    public Dictionary<Guid, long> Plays { get; } = [];
    public HashSet<(Guid GameId, string Subject)> Likes { get; } = [];

    public Task<int> SetAsync(Guid gameId, string subject, bool liked, DateTimeOffset at,
        CancellationToken ct = default)
    {
        if (liked) Likes.Add((gameId, subject));
        else Likes.Remove((gameId, subject));
        return Task.FromResult(Likes.Count(l => l.GameId == gameId));
    }

    public Task<bool> IsLikedAsync(Guid gameId, string subject, CancellationToken ct = default) =>
        Task.FromResult(Likes.Contains((gameId, subject)));

    public Task<IReadOnlyDictionary<Guid, GameCounts>> CountAsync(IReadOnlyCollection<Guid> gameIds,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, GameCounts>>(gameIds.Distinct().ToDictionary(id => id,
            id => new GameCounts(Plays.GetValueOrDefault(id), Likes.Count(l => l.GameId == id))));
}

public sealed class FakeGrants : IPlayGrantRepository
{
    public PersonPlayGrant? Grant { get; set; }

    public Task<PersonPlayGrant?> GetAsync(Guid gameId, string subject, CancellationToken cancellationToken = default) =>
        Task.FromResult(Grant?.GameId == gameId && Grant.Subject == subject ? Grant : null);
}

/// <summary>
/// Ready media for handler tests that only list it: the current images (<see cref="Ready"/>), and the ones players see
/// (<see cref="Live"/>, the same as the current ones for a game it doesn't list).
/// </summary>
public sealed class FakeReadyMedia : IGameMediaRepository
{
    public Dictionary<Guid, IReadOnlyList<GameMediaItem>> Ready { get; } = new();
    public Dictionary<Guid, IReadOnlyList<GameMediaItem>> Live { get; } = new();

    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<GameMediaItem>>> ListReadyAsync(
        IReadOnlyCollection<Guid> gameIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<GameMediaItem>>>(gameIds.ToDictionary(id => id,
            id => Ready.GetValueOrDefault(id) ?? []));

    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<GameMediaItem>>> ListLiveAsync(
        IReadOnlyCollection<Guid> gameIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<GameMediaItem>>>(gameIds.ToDictionary(id => id,
            id => Live.GetValueOrDefault(id) ?? Ready.GetValueOrDefault(id) ?? []));

    public Task<IReadOnlyList<GameMediaItem>> ListAsync(Guid gameId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public async Task<GameMediaItem?> GetLiveAsync(Guid gameId, Guid mediaId, CancellationToken ct = default) =>
        (await ListLiveAsync([gameId], ct))[gameId].SingleOrDefault(image => image.Id == mediaId);

    public Task<GameMediaItem?> GetAsync(Guid gameId, Guid mediaId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<(MediaAddOutcome Outcome, GameMediaItem? Item)> AddPendingAsync(NewGameMedia media, bool draftOnly,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<(MediaChangeOutcome Outcome, GameMediaItem? Item)> UpdateAsync(Guid gameId, Guid mediaId,
        Ayrport.Domain.Media.GameMediaKind kind, string altText, string? caption, DateTimeOffset now, bool draftOnly,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<MediaChangeOutcome> ReorderAsync(Guid gameId, IReadOnlyList<Guid> mediaIds, DateTimeOffset now, bool draftOnly,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<MediaChangeOutcome> DeleteAsync(Guid gameId, Guid mediaId, DateTimeOffset now, bool draftOnly = false,
        CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>A clock whose timers fire at once: a time budget is spent the moment it starts.</summary>
public sealed class ExpiringClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        System.CreateTimer(callback, state, TimeSpan.Zero, period);
}
