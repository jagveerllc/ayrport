using MediatR;

namespace Ayrport.Application.Works;

/// <summary>The works a person saved for later.</summary>
public interface IBookmarkStore
{
    /// <summary>The saved works, latest first.</summary>
    Task<IReadOnlyList<Guid>> ListAsync(string owner, int take, CancellationToken ct = default);

    Task<int> CountAsync(string owner, CancellationToken ct = default);

    /// <summary>Saves the work; one that is saved already keeps its place.</summary>
    Task AddAsync(string owner, Guid workId, DateTimeOffset at, CancellationToken ct = default);

    Task RemoveAsync(string owner, Guid workId, CancellationToken ct = default);
}

/// <summary><c>GET /api/bookmarks</c>: the cards of the saved works that can still be shown.</summary>
public sealed record ListBookmarksQuery(string? Subject) : IRequest<IReadOnlyList<WorkCard>>;

public sealed class ListBookmarksQueryHandler(IBookmarkStore store, IWorkCatalog works)
    : IRequestHandler<ListBookmarksQuery, IReadOnlyList<WorkCard>>
{
    public async Task<IReadOnlyList<WorkCard>> Handle(ListBookmarksQuery request, CancellationToken cancellationToken)
    {
        if (request.Subject is not { } owner) return [];
        var ids = await store.ListAsync(owner, SaveBookmarkCommandHandler.MaxBookmarks, cancellationToken);
        var cards = await works.ResolveAsync(ids, owner, cancellationToken);
        return ids.Where(cards.ContainsKey).Select(id => cards[id]).ToArray();
    }
}

public enum BookmarkOutcome { Ok, NotFound, LimitReached }

/// <summary><c>PUT /api/bookmarks/{id}</c>: saves a work the person can open. Idempotent.</summary>
public sealed record SaveBookmarkCommand(string? Subject, Guid WorkId) : IRequest<BookmarkOutcome>;

public sealed class SaveBookmarkCommandHandler(IBookmarkStore store, IWorkCatalog works, TimeProvider clock)
    : IRequestHandler<SaveBookmarkCommand, BookmarkOutcome>
{
    public const int MaxBookmarks = 500;

    public async Task<BookmarkOutcome> Handle(SaveBookmarkCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is not { } owner ||
            !(await works.ResolveAsync([request.WorkId], owner, cancellationToken)).ContainsKey(request.WorkId))
            return BookmarkOutcome.NotFound;
        if (await store.CountAsync(owner, cancellationToken) >= MaxBookmarks) return BookmarkOutcome.LimitReached;
        await store.AddAsync(owner, request.WorkId, clock.GetUtcNow(), cancellationToken);
        return BookmarkOutcome.Ok;
    }
}

/// <summary><c>DELETE /api/bookmarks/{id}</c>. Idempotent.</summary>
public sealed record RemoveBookmarkCommand(string? Subject, Guid WorkId) : IRequest;

public sealed class RemoveBookmarkCommandHandler(IBookmarkStore store) : IRequestHandler<RemoveBookmarkCommand>
{
    public async Task Handle(RemoveBookmarkCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is { } owner) await store.RemoveAsync(owner, request.WorkId, cancellationToken);
    }
}
