using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;

namespace Ayrport.Tests.TestSupport;

/// <summary>Works by id, for handler tests; the catalog's candidates are every public published work.</summary>
public sealed class FakeWorks : IWorkRepository
{
    private readonly Dictionary<Guid, WorkDetails> works = new();

    public Func<CancellationToken, Task>? BeforeCatalog { get; set; }
    public int Reads { get; private set; }

    public FakeWorks With(WorkSnapshot work, string title = "A game", IReadOnlyList<string>? labels = null) =>
        With(new WorkDetails(work, "a-game", title, "About a game.", new(ContentRating.ForEveryone, [])) { Labels = labels ?? [] });

    public FakeWorks With(WorkDetails work)
    {
        works[work.Access.Id] = work;
        return this;
    }

    public Task<WorkDetails?> GetAsync(Guid workId, CancellationToken cancellationToken = default)
    {
        Reads++;
        return Task.FromResult(works.GetValueOrDefault(workId));
    }

    public Task<Guid?> FindAsync(string workspaceId, string slug, CancellationToken cancellationToken = default) =>
        Task.FromResult(works.Values.Where(w => w.Access.WorkspaceId == workspaceId && w.Slug == slug).Select(w => (Guid?)w.Access.Id)
            .SingleOrDefault());

    /// <summary>Each work's active version.</summary>
    public Dictionary<Guid, ActiveVersion> Versions { get; } = [];

    public Task<ActiveVersion?> GetActiveAsync(Guid workId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Versions.GetValueOrDefault(workId));

    /// <summary>The order of the last catalog read.</summary>
    public CatalogOrder? LastOrder { get; private set; }

    public async Task<IReadOnlyList<CatalogCandidate>> ListCatalogCandidatesAsync(string? viewer, CatalogOrder order,
        CatalogCursor? after, int take, CatalogSearch? search = null, CancellationToken cancellationToken = default)
    {
        LastOrder = order;
        if (BeforeCatalog is not null)
            await BeforeCatalog(cancellationToken);
        return after is not null ? [] : works.Values
            .Where(g => g.Access is { IsPublished: true, Audience: WorkAudience.Public })
            .Where(g => search?.Labels is null || search.Labels.All(filter => Has(g, filter)))
            .Where(g => search?.Touch != true || g.Inputs.Contains("touch"))
            .Where(g => search?.Category is not { } category || g.Categories.Contains(category))
            .Where(g => search?.Similar is null || g.Access.Id != search.Similar.WorkId && Has(g, search.Similar.Label))
            .Where(g => search is null || search.Words.All(word =>
                g.Title.Contains(search.Close ? word[..3] : word, StringComparison.OrdinalIgnoreCase) ||
                g.Description.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .Select(g => new CatalogCandidate(g, new CatalogCursor(0, DateTimeOffset.UnixEpoch, g.Access.Id)))
            .Take(take).ToList();

        static bool Has(WorkDetails work, LabelFilter filter) =>
            work.Labels.Intersect(filter.Labels).Any() != filter.Without;
    }
}

/// <summary>Likes and counts in memory: <see cref="Plays"/> per work, likes as (work, subject) pairs.</summary>
public sealed class FakeWorkLikes : IWorkLikes
{
    public Dictionary<Guid, long> Plays { get; } = [];
    public HashSet<(Guid WorkId, string Subject)> Likes { get; } = [];

    public Task<int> SetAsync(Guid workId, string subject, bool liked, DateTimeOffset at,
        CancellationToken ct = default)
    {
        if (liked) Likes.Add((workId, subject));
        else Likes.Remove((workId, subject));
        return Task.FromResult(Likes.Count(l => l.WorkId == workId));
    }

    public Task<bool> IsLikedAsync(Guid workId, string subject, CancellationToken ct = default) =>
        Task.FromResult(Likes.Contains((workId, subject)));

    public Task<IReadOnlyDictionary<Guid, WorkCounts>> CountAsync(IReadOnlyCollection<Guid> workIds,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, WorkCounts>>(workIds.Distinct().ToDictionary(id => id,
            id => new WorkCounts(Plays.GetValueOrDefault(id), Likes.Count(l => l.WorkId == id))));
}

public sealed class FakeGrants : IPlayGrantRepository
{
    public PersonPlayGrant? Grant { get; set; }

    public Task<PersonPlayGrant?> GetAsync(Guid workId, string subject, CancellationToken cancellationToken = default) =>
        Task.FromResult(Grant?.WorkId == workId && Grant.Subject == subject ? Grant : null);
}

/// <summary>The pictures that players see of a work, for handler tests that only list them.</summary>
public sealed class FakeReadyMedia : IWorkMediaRepository
{
    public Dictionary<Guid, IReadOnlyList<WorkMediaItem>> Ready { get; } = new();

    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<WorkMediaItem>>> ListShownAsync(
        IReadOnlyCollection<Guid> workIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<WorkMediaItem>>>(workIds.ToDictionary(id => id,
            id => Ready.GetValueOrDefault(id) ?? []));

    public Task<IReadOnlyList<WorkMediaItem>> ListAsync(Guid workId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<WorkMediaItem?> GetAsync(Guid workId, Guid mediaId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<(MediaAddOutcome Outcome, WorkMediaItem? Item)> AddPendingAsync(NewWorkMedia media, bool draftOnly,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<(MediaChangeOutcome Outcome, WorkMediaItem? Item)> UpdateAsync(Guid workId, Guid mediaId,
        Ayrport.Domain.Media.WorkMediaKind kind, string altText, string? caption, DateTimeOffset now, bool draftOnly,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<MediaChangeOutcome> ReorderAsync(Guid workId, IReadOnlyList<Guid> mediaIds, DateTimeOffset now, bool draftOnly,
        CancellationToken ct = default) => throw new NotSupportedException();

    public Task<MediaChangeOutcome> DeleteAsync(Guid workId, Guid mediaId, DateTimeOffset now, bool draftOnly = false,
        CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>A clock whose timers fire at once: a time budget is spent the moment it starts.</summary>
public sealed class ExpiringClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        System.CreateTimer(callback, state, TimeSpan.Zero, period);
}
