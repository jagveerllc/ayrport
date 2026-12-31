using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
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

public sealed record CollectionItem(WorkCard Work, string? Note);

/// <summary>A collection as its viewer sees it: only the works they may open.</summary>
/// <param name="Hidden">Only its owner still sees it: a moderator hid it.</param>
/// <param name="CoverId">The work that its owner chose for the cover.</param>
/// <param name="Color">What its owner lets it stand on (<see cref="CollectionColor"/>). Null for none.</param>
/// <param name="Upload">For its owner, a picture that isn't the cover: still being checked, or refused.</param>
public sealed record CollectionView(Guid Id, string Title, string Introduction, string Visibility, long Revision,
    bool Mine, bool Hidden, Guid? CoverId, ProfileSummary? Maker, IReadOnlyList<CollectionItem> Items, string? Color,
    CollectionCover? Cover, CoverUpload? Upload);

/// <param name="Color">As it is stored: empty for none.</param>
/// <param name="Picture">The cover that its owner uploaded.</param>
public sealed record StoredCollection(Guid Id, string Owner, string Title, string Introduction, string Visibility,
    long Revision, Guid? CoverId, IReadOnlyList<CollectionEntry> Entries, bool Hidden = false,
    ProfileSummary? Maker = null, string Color = "", CollectionPicture? Picture = null, CoverUpload? Upload = null)
{
    /// <summary>Its owner, as next to a title that is as open as this.</summary>
    public ProfileSummary? ShownMaker =>
        Visibility == CollectionVisibility.Public ? Maker : Maker?.NextTo(WorkAudience.Unlisted);
}

public sealed record OwnCollection(long Revision, string Visibility, Guid? CoverId, IReadOnlyList<CollectionEntry> Entries);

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
    /// One page of the public collections, or of the viewer's own. Leaves out deleted owners, those whom the viewer doesn't
    /// see and what a moderator hid, except from its owner's own.
    /// </summary>
    Task<CollectionMatches> PageAsync(CollectionSearch search, string? viewer, CancellationToken ct = default);

    /// <summary>Those of the given collections that the viewer may open, in the order asked.</summary>
    Task<IReadOnlyList<StoredCollection>> FindVisibleAsync(IReadOnlyList<Guid> ids, string? viewer, CancellationToken ct = default);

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
    Task<CollectionResult> SaveAsync(StoredCollection collection, int most, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>Its cover's files go after it.</summary>
    Task DeleteAsync(Guid id, string owner, DateTimeOffset at, CancellationToken ct = default);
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
        var mine = found.Owner == request.Viewer;
        return new CollectionView(found.Id, found.Title, found.Introduction, found.Visibility, found.Revision,
            mine, found.Hidden, found.CoverId is { } cover && cards.ContainsKey(cover) ? cover : null, found.ShownMaker,
            found.Entries.Where(e => cards.ContainsKey(e.Id))
                .Select(e => new CollectionItem(cards[e.Id], e.Note)).ToArray(),
            CollectionColor.Shown(found.Color), CollectionCover.Of(found, cards), mine ? found.Upload : null);
    }
}

/// <summary>
/// <c>PUT /api/collections/{id}</c>: creates the owner's collection (<see cref="Revision"/> 0) or replaces the one they
/// last read. Works in it that can't be shown right now stay in their places: their owner didn't see them, so didn't take
/// them out. Sharing it needs publishing to be on, and a handle.
/// </summary>
/// <param name="PrivateOnly">For a key that may not publish: it neither shares a collection nor changes a shared one.</param>
public sealed record SaveCollectionCommand(string? Subject, Guid Id, string? Title, string? Introduction,
    string? Visibility, IReadOnlyList<CollectionEntry>? Entries, Guid? CoverId, string? Color, long Revision, bool PrivateOnly = false)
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
        RuleFor(x => x.Color).Must(color => color is null || CollectionColor.Read(color) is not null)
            .WithMessage("Use a color such as #1b3a5c, or none.");
    }
}

public sealed class SaveCollectionCommandHandler(ICollectionStore store, IWorkCatalog works, InstanceConfiguration instance,
    IMakers people, TimeProvider clock) : IRequestHandler<SaveCollectionCommand, CollectionResult>
{
    public const int MaxCollections = 50;

    public async Task<CollectionResult> Handle(SaveCollectionCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is not { } owner) return CollectionOutcome.NotFound;
        var own = await store.FindOwnAsync(request.Id, owner, cancellationToken);
        if (own is not null)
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
        var entries = request.Entries!.ToList();
        var ids = entries.Select(e => e.Id).ToHashSet();
        var others = own?.Entries.Index().Where(e => !ids.Contains(e.Item.Id)).ToArray() ?? [];
        var shown = await works.OpenAsync([.. ids, .. others.Select(e => e.Item.Id)], owner, cancellationToken);
        if (!ids.IsSubsetOf(shown)) return CollectionOutcome.WorkUnavailable;
        var hidden = others.Where(e => !shown.Contains(e.Item.Id)).Take(SaveCollectionCommandValidator.MaxEntries - ids.Count).ToArray();
        foreach (var (place, entry) in hidden) entries.Insert(Math.Min(place, entries.Count), entry);
        var cover = request.CoverId ?? (hidden.Any(e => e.Item.Id == own!.CoverId) ? own!.CoverId : null);

        return await store.SaveAsync(new StoredCollection(request.Id, owner, request.Title!.Trim(),
            request.Introduction?.Trim() ?? "", request.Visibility!, request.Revision, cover, entries,
            Color: CollectionColor.Read(request.Color ?? "")!), MaxCollections, clock.GetUtcNow(), cancellationToken);
    }
}

/// <summary><c>DELETE /api/collections/{id}</c>. Idempotent.</summary>
public sealed record DeleteCollectionCommand(string? Subject, Guid Id) : IRequest;

public sealed class DeleteCollectionCommandHandler(ICollectionStore store, TimeProvider clock) : IRequestHandler<DeleteCollectionCommand>
{
    public async Task Handle(DeleteCollectionCommand request, CancellationToken cancellationToken)
    {
        if (request.Subject is { } owner) await store.DeleteAsync(request.Id, owner, clock.GetUtcNow(), cancellationToken);
    }
}
