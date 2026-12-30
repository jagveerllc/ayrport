using MediatR;

namespace Ayrport.Application.Works;

/// <summary>The works and the collections a person saved for later. Nobody else learns of them, and no list counts them.</summary>
public interface IBookmarkStore
{
    /// <summary>The saved works, latest first.</summary>
    Task<IReadOnlyList<Guid>> ListAsync(string owner, int take, CancellationToken ct = default);

    /// <summary>
    /// Saves the work; one that is saved already keeps its place. False when the owner has <paramref name="most"/> others.
    /// </summary>
    Task<bool> AddAsync(string owner, Guid workId, int most, DateTimeOffset at, CancellationToken ct = default);

    Task RemoveAsync(string owner, Guid workId, CancellationToken ct = default);

    /// <summary>The saved collections, latest first.</summary>
    Task<IReadOnlyList<Guid>> ListCollectionsAsync(string owner, int take, CancellationToken ct = default);

    /// <summary>As <see cref="AddAsync"/>, with a limit of its own.</summary>
    Task<bool> AddCollectionAsync(string owner, Guid collectionId, int most, DateTimeOffset at, CancellationToken ct = default);

    Task RemoveCollectionAsync(string owner, Guid collectionId, CancellationToken ct = default);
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
        var cards = await works.ResolveOwnAsync(ids, owner, ct: cancellationToken);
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
            !(await works.ResolveOwnAsync([request.WorkId], owner, ct: cancellationToken)).ContainsKey(request.WorkId))
            return BookmarkOutcome.NotFound;
        return await store.AddAsync(owner, request.WorkId, MaxBookmarks, clock.GetUtcNow(), cancellationToken)
            ? BookmarkOutcome.Ok : BookmarkOutcome.LimitReached;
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

/// <summary><c>GET /api/bookmarks/collections</c>: the cards of the saved collections that the person may still open.</summary>
public sealed record ListSavedCollectionsQuery(string? Subject) : IRequest<IReadOnlyList<CollectionCard>>;

public sealed class ListSavedCollectionsQueryHandler(IBookmarkStore store, ICollectionStore collections, CollectionCards cards)
    : IRequestHandler<ListSavedCollectionsQuery, IReadOnlyList<CollectionCard>>
{
    public async Task<IReadOnlyList<CollectionCard>> Handle(ListSavedCollectionsQuery request, CancellationToken cancellationToken)
    {
        if (request.Subject is not { } owner) return [];
        var ids = await store.ListCollectionsAsync(owner, KeepCollectionCommandHandler.MaxCollections, cancellationToken);
        return await cards.OfAsync(await collections.FindVisibleAsync(ids, owner, cancellationToken), owner, cancellationToken);
    }
}

/// <summary><c>PUT /api/bookmarks/collections/{id}</c>: saves a collection the person can open. Idempotent.</summary>
public sealed record KeepCollectionCommand(string? Subject, Guid CollectionId) : IRequest<BookmarkOutcome>;

public sealed class KeepCollectionCommandHandler(IBookmarkStore store, ICollectionStore collections, TimeProvider clock)
    : IRequestHandler<KeepCollectionCommand, BookmarkOutcome>
{
    public const int MaxCollections = 100;

    public async Task<BookmarkOutcome> Handle(KeepCollectionCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is not { } owner ||
            await collections.FindVisibleAsync(request.CollectionId, owner, cancellationToken) is null) return BookmarkOutcome.NotFound;
        return await store.AddCollectionAsync(owner, request.CollectionId, MaxCollections, clock.GetUtcNow(), cancellationToken)
            ? BookmarkOutcome.Ok : BookmarkOutcome.LimitReached;
    }
}

/// <summary><c>DELETE /api/bookmarks/collections/{id}</c>. Idempotent.</summary>
public sealed record DropCollectionCommand(string? Subject, Guid CollectionId) : IRequest;

public sealed class DropCollectionCommandHandler(IBookmarkStore store) : IRequestHandler<DropCollectionCommand>
{
    public async Task Handle(DropCollectionCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is { } owner) await store.RemoveCollectionAsync(owner, request.CollectionId, cancellationToken);
    }
}
