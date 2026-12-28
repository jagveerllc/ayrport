using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;

namespace Ayrport.Application.Works;

public static class CollectionVisibility
{
    public const string Public = "public";
    public const string Unlisted = "unlisted";
    public const string Private = "private";

    public static bool IsVisibility(string? value) => value is Public or Unlisted or Private;
}

/// <summary>One work of a collection, with its owner's note. A reference, never a copy of the work.</summary>
public sealed record CollectionEntry(Guid Id, string? Note);

/// <param name="Hidden">Only its owner still sees it: a moderator hid it.</param>
public sealed record CollectionSummary(Guid Id, string Title, string Introduction, string Visibility, bool Mine,
    bool Hidden, ProfileSummary? Maker);
public sealed record CollectionItem(WorkCard Work, string? Note);

/// <summary>A collection as its viewer sees it: only the works they may open.</summary>
public sealed record CollectionView(Guid Id, string Title, string Introduction, string Visibility, long Revision,
    bool Mine, bool Hidden, Guid? CoverId, ProfileSummary? Maker, IReadOnlyList<CollectionItem> Items);

public sealed record StoredCollection(Guid Id, string Owner, string Title, string Introduction, string Visibility,
    long Revision, Guid? CoverId, IReadOnlyList<CollectionEntry> Entries, bool Hidden = false,
    ProfileSummary? Maker = null);

public sealed record OwnCollection(long Revision, string Visibility);

public sealed record CollectionSaved(Guid Id, long Revision);

public enum CollectionOutcome { Ok, NotFound, Conflict, LimitReached, WorkUnavailable, PublishNeeded }

public sealed record CollectionResult(CollectionOutcome Outcome, CollectionSaved? Value = null)
{
    public static implicit operator CollectionResult(CollectionOutcome outcome) => new(outcome);
}

/// <summary>This installation's collections.</summary>
public interface ICollectionStore
{
    /// <summary>
    /// The viewer's own collections and then the public ones, latest first, or only the public ones of one profile. Leaves
    /// out deleted owners, those whom the viewer doesn't see and what a moderator hid.
    /// </summary>
    Task<IReadOnlyList<CollectionSummary>> ListAsync(string? viewer, string? maker, int take, CancellationToken ct = default);

    /// <summary>The pages of the public collections, latest first.</summary>
    Task<IReadOnlyList<CollectionPage>> ListPublicAsync(int most, CancellationToken ct = default);

    /// <summary>A collection the viewer may open: their own, a public or an unlisted one.</summary>
    Task<StoredCollection?> FindVisibleAsync(Guid id, string? viewer, CancellationToken ct = default);

    /// <summary>The owner's collection as it is now, or null when they have none with this id.</summary>
    Task<OwnCollection?> FindOwnAsync(Guid id, string owner, CancellationToken ct = default);

    /// <summary>
    /// Creates (<see cref="StoredCollection.Revision"/> 0) or replaces the collection that still has this revision. A
    /// conflict when it changed meanwhile or the id is taken; a new one needs the owner to have fewer than
    /// <paramref name="most"/>.
    /// </summary>
    Task<CollectionResult> SaveAsync(StoredCollection collection, int most, DateTimeOffset at,
        CancellationToken ct = default);

    Task DeleteAsync(Guid id, string owner, CancellationToken ct = default);
}

/// <summary><c>GET /api/collections</c>.</summary>
/// <param name="Maker">Only the public ones of this profile.</param>
public sealed record ListCollectionsQuery(string? Viewer, string? Maker) : IRequest<IReadOnlyList<CollectionSummary>>;

public sealed class ListCollectionsQueryHandler(ICollectionStore store)
    : IRequestHandler<ListCollectionsQuery, IReadOnlyList<CollectionSummary>>
{
    public const int MaxListed = 100;

    public Task<IReadOnlyList<CollectionSummary>> Handle(ListCollectionsQuery request,
        CancellationToken cancellationToken) =>
        store.ListAsync(request.Viewer, request.Maker, MaxListed, cancellationToken);
}

/// <summary><c>GET /api/collections/{id}</c>: null when the viewer may not open it.</summary>
public sealed record GetCollectionQuery(string? Viewer, Guid Id) : IRequest<CollectionView?>;

public sealed class GetCollectionQueryHandler(ICollectionStore store, IWorkCatalog works)
    : IRequestHandler<GetCollectionQuery, CollectionView?>
{
    public async Task<CollectionView?> Handle(GetCollectionQuery request, CancellationToken cancellationToken)
    {
        if (await store.FindVisibleAsync(request.Id, request.Viewer, cancellationToken) is not { } found) return null;
        var cards = await works.ResolveAsync(found.Entries.Select(e => e.Id).ToArray(), request.Viewer,
            cancellationToken);
        return new CollectionView(found.Id, found.Title, found.Introduction, found.Visibility, found.Revision,
            found.Owner == request.Viewer, found.Hidden, found.CoverId is { } cover && cards.ContainsKey(cover) ? cover : null,
            found.Visibility == CollectionVisibility.Public ? found.Maker : found.Maker?.NextTo(GameAudience.Unlisted),
            found.Entries.Where(e => cards.ContainsKey(e.Id))
                .Select(e => new CollectionItem(cards[e.Id], e.Note)).ToArray());
    }
}

/// <summary>
/// <c>PUT /api/collections/{id}</c>: creates the owner's collection (<see cref="Revision"/> 0) or replaces the one they
/// last read. Sharing it needs publishing to be on, and a handle.
/// </summary>
/// <param name="PrivateOnly">For a key that may not publish: it neither shares a collection nor changes a shared one.</param>
public sealed record SaveCollectionCommand(string? Subject, Guid Id, string? Title, string? Introduction,
    string? Visibility, IReadOnlyList<CollectionEntry>? Entries, Guid? CoverId, long Revision, bool PrivateOnly = false)
    : IRequest<CollectionResult>;

public sealed class SaveCollectionCommandValidator : AbstractValidator<SaveCollectionCommand>
{
    public const int MaxEntries = 100;

    public SaveCollectionCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Title).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Introduction).MaximumLength(1500);
        RuleFor(x => x.Visibility).Must(CollectionVisibility.IsVisibility)
            .WithMessage("Choose public, unlisted or private.");
        RuleFor(x => x.Revision).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Entries).Must(entries => entries is { Count: <= MaxEntries } &&
                entries.All(e => e is not null && !(e.Note?.Length > 500)) &&
                entries.DistinctBy(e => e.Id).Count() == entries.Count)
            .WithMessage($"Add up to {MaxEntries} different works, each with a note of up to 500 characters.");
        RuleFor(x => x.CoverId).Must((request, cover) =>
                cover is null || request.Entries?.Any(e => e?.Id == cover) == true)
            .WithMessage("The cover must be one of the works.");
    }
}

public sealed class SaveCollectionCommandHandler(ICollectionStore store, IWorkCatalog works, InstanceConfiguration instance,
    IMakers people, TimeProvider clock) : IRequestHandler<SaveCollectionCommand, CollectionResult>
{
    public const int MaxCollections = 50;

    public async Task<CollectionResult> Handle(SaveCollectionCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is not { } owner) return CollectionOutcome.NotFound;
        if (await store.FindOwnAsync(request.Id, owner, cancellationToken) is { } own)
        {
            if (own.Revision != request.Revision) return CollectionOutcome.Conflict;
            if (request.PrivateOnly && own.Visibility != CollectionVisibility.Private) return CollectionOutcome.PublishNeeded;
        }
        else if (request.Revision != 0)
        {
            return CollectionOutcome.NotFound;
        }
        if (request.Visibility != CollectionVisibility.Private)
        {
            if (request.PrivateOnly) return CollectionOutcome.PublishNeeded;
            if (!instance.Enabled("publishing")) return CollectionOutcome.NotFound;
            await people.RequirePublicPersonAsync(owner, cancellationToken);
        }
        var ids = request.Entries!.Select(e => e.Id).ToArray();
        if ((await works.ResolveAsync(ids, owner, cancellationToken)).Count != ids.Length)
            return CollectionOutcome.WorkUnavailable;

        return await store.SaveAsync(new StoredCollection(request.Id, owner, request.Title!.Trim(),
            request.Introduction?.Trim() ?? "", request.Visibility!, request.Revision, request.CoverId,
            request.Entries!), MaxCollections, clock.GetUtcNow(), cancellationToken);
    }
}

/// <summary><c>DELETE /api/collections/{id}</c>. Idempotent.</summary>
public sealed record DeleteCollectionCommand(string? Subject, Guid Id) : IRequest;

public sealed class DeleteCollectionCommandHandler(ICollectionStore store) : IRequestHandler<DeleteCollectionCommand>
{
    public async Task Handle(DeleteCollectionCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is { } owner) await store.DeleteAsync(request.Id, owner, cancellationToken);
    }
}
