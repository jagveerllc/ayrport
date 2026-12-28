using Ayrport.Application.Access;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using FluentValidation;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;

namespace Ayrport.Application.Works;

/// <summary>A small picture of a work, for the card of a collection it is in.</summary>
/// <param name="Color">What the work's page stands on. Null for none.</param>
public sealed record CollectionPeek(Guid Id, string Kind, string Title, string CoverUrl, string? Color);

/// <summary>What a list shows of a collection.</summary>
/// <param name="Hidden">Only its owner still sees it: a moderator hid it.</param>
/// <param name="Works">How many of its works the viewer may open.</param>
/// <param name="Kinds">The kinds of those works, the most frequent first.</param>
/// <param name="Peek">A few of its works that have a picture, other than the cover, of as many kinds as possible.</param>
/// <param name="Saved">The viewer saved it.</param>
public sealed record CollectionCard(Guid Id, string Title, string Introduction, string Visibility, bool Mine, bool Hidden,
    ProfileSummary? Maker, string? Color, CollectionCover? Cover, int Works, IReadOnlyList<string> Kinds,
    IReadOnlyList<CollectionPeek> Peek, bool Saved);

/// <param name="Total">How many collections match, on all pages.</param>
/// <param name="Colors">The color families (<see cref="ColorFamilies"/>) that a choice of color would find something in.</param>
public sealed record CollectionList(IReadOnlyList<CollectionCard> Items, string? NextCursor, int Total,
    IReadOnlyList<string> Colors);

public static class CollectionSorts
{
    public const string New = "new";
    public const string Shuffle = "shuffle";

    public static bool IsSort(string? sort) => sort is New or Shuffle;
}

/// <param name="Color">One of <see cref="ColorFamilies"/>.</param>
/// <param name="Maker">Only the ones of this profile.</param>
/// <param name="Mine">The viewer's own ones, whoever may see them, instead of the public ones.</param>
/// <param name="Following">Only the ones of people whom the viewer follows.</param>
/// <param name="Cursor">Its moment also decides the order of a shuffled list, so that every page continues the same one.</param>
public sealed record CollectionSearch(IReadOnlyList<string> Words, string? Kind, string? Color, string? Maker, bool Mine,
    bool Following, string Sort, WorkCursor Cursor)
{
    public const int Size = 24;
}

/// <summary>One page of what a search found, and what all pages have together.</summary>
public sealed record CollectionMatches(IReadOnlyList<StoredCollection> Items, bool More, int Total, IReadOnlyList<string> Colors);

/// <summary>
/// <c>GET /api/collections</c>: null for a kind this installation doesn't list. A search looks at titles, introductions,
/// owners and the names of the works inside.
/// </summary>
public sealed record ListCollectionsQuery(string? Viewer, string? Query = null, string? Kind = null, string? Color = null,
    string? Maker = null, bool Mine = false, bool Following = false, string Sort = CollectionSorts.New, string? Cursor = null)
    : IRequest<CollectionList?>;

public sealed class ListCollectionsQueryValidator : AbstractValidator<ListCollectionsQuery>
{
    public ListCollectionsQueryValidator(TimeProvider clock)
    {
        RuleFor(x => x.Query).MaximumLength(CatalogSearch.MaxLength);
        RuleFor(x => x.Maker).MaximumLength(64);
        RuleFor(x => x.Color).Must(color => color is null || ColorFamilies.All.Contains(color))
            .WithMessage($"Choose one of these colors: {string.Join(", ", ColorFamilies.All)}.");
        RuleFor(x => x.Sort).Must(CollectionSorts.IsSort).WithMessage("Sort by new or shuffle.");
        RuleFor(x => x.Cursor).Must(cursor => WorkCursor.Parse(cursor, clock.GetUtcNow()) is not null)
            .WithMessage("This cursor is not one from an earlier page.");
    }
}

public sealed class ListCollectionsQueryHandler(ICollectionStore store, CollectionCards cards, CatalogOptions catalog,
    StoryOptions stories, TimeProvider clock) : IRequestHandler<ListCollectionsQuery, CollectionList?>
{
    public async Task<CollectionList?> Handle(ListCollectionsQuery request, CancellationToken cancellationToken)
    {
        if (request.Kind is { } kind && !catalog.Discoverable(kind, stories)) return null;
        var cursor = WorkCursor.Parse(request.Cursor, clock.GetUtcNow())!.Value;
        var found = await store.PageAsync(new CollectionSearch(CatalogSearch.WordsOf(request.Query), request.Kind,
            request.Color, request.Maker, request.Mine, request.Following, request.Sort, cursor), request.Viewer, cancellationToken);
        return new CollectionList(await cards.OfAsync(found.Items, request.Viewer, cancellationToken),
            found.More ? cursor.Next() : null, found.Total, found.Colors);
    }
}

/// <summary><c>POST /api/collections/resolve</c>: the cards of those of the named collections that the viewer may open.</summary>
public sealed record ResolveCollectionsQuery(string? Viewer, IReadOnlyList<Guid>? Ids) : IRequest<IReadOnlyList<CollectionCard>>;

public sealed class ResolveCollectionsQueryValidator : AbstractValidator<ResolveCollectionsQuery>
{
    public const int MaxCollections = 100;

    public ResolveCollectionsQueryValidator() =>
        RuleFor(x => x.Ids).NotNull().Must(ids => ids is null || ids.Count <= MaxCollections)
            .WithMessage($"Name up to {MaxCollections} collections.");
}

public sealed class ResolveCollectionsQueryHandler(ICollectionStore store, CollectionCards cards)
    : IRequestHandler<ResolveCollectionsQuery, IReadOnlyList<CollectionCard>>
{
    public async Task<IReadOnlyList<CollectionCard>> Handle(ResolveCollectionsQuery request, CancellationToken cancellationToken) =>
        await cards.OfAsync(await store.FindVisibleAsync(request.Ids!.Distinct().ToArray(), request.Viewer, cancellationToken),
            request.Viewer, cancellationToken);
}

/// <summary>Turns collections into cards, with one look at the works of all of them together.</summary>
public sealed class CollectionCards(IWorkCatalog works)
{
    private const int Peeks = 3;

    /// <summary>How many works of a collection are looked at for a cover and for <see cref="Peeks"/>: not every work has a picture.</summary>
    private const int Candidates = 8;

    public async Task<IReadOnlyList<CollectionCard>> OfAsync(IReadOnlyList<StoredCollection> collections, string? viewer,
        CancellationToken ct)
    {
        if (collections.Count == 0) return [];
        var kinds = await works.KindsAsync(collections.SelectMany(c => c.Entries.Select(e => e.Id)).Distinct().ToArray(), viewer, ct);
        var looked = collections.ToDictionary(c => c.Id, c => Varied(c, kinds).Take(Candidates).ToArray());
        var cards = await works.ResolveAsync(looked.Values.SelectMany(ids => ids).Distinct().ToArray(), viewer, ct);
        return [.. collections.Select(c => Of(c, kinds, looked[c.Id], cards, viewer))];
    }

    private static CollectionCard Of(StoredCollection collection, IReadOnlyDictionary<Guid, string> kinds, Guid[] looked,
        IReadOnlyDictionary<Guid, WorkCard> cards, string? viewer)
    {
        var shown = collection.Entries.Where(e => kinds.ContainsKey(e.Id)).Select(e => kinds[e.Id]).ToArray();
        var cover = CollectionCover.Of(collection, cards);
        var peek = looked.Select(cards.GetValueOrDefault).OfType<WorkCard>()
            .Where(work => work.CoverUrl is not null && work.CoverUrl != cover?.Url).Take(Peeks)
            .Select(work => new CollectionPeek(work.Id, work.Kind, work.Title, work.CoverUrl!, work.Color));
        return new CollectionCard(collection.Id, collection.Title, collection.Introduction, collection.Visibility,
            collection.Owner == viewer, collection.Hidden, collection.ShownMaker, TitleColor.Shown(collection.Color), cover,
            shown.Length, [.. shown.CountBy(kind => kind).OrderByDescending(k => k.Value).Select(k => k.Key)], [.. peek], collection.Saved);
    }

    /// <summary>The chosen cover first, and then the first work of each kind, the second of each, and so on.</summary>
    private static IEnumerable<Guid> Varied(StoredCollection collection, IReadOnlyDictionary<Guid, string> kinds) =>
        collection.Entries.Select(e => e.Id).Where(kinds.ContainsKey).GroupBy(id => kinds[id])
            .SelectMany(group => group.Select((id, turn) => (id, turn)))
            .OrderByDescending(x => x.id == collection.CoverId).ThenBy(x => x.turn).Select(x => x.id);
}

/// <summary>The names that people use for colors. A search by color finds the collections whose color belongs to one.</summary>
public static class ColorFamilies
{
    public const string Gray = "gray";

    /// <summary>In the order of the rainbow. Each one but gray ends at a hue in degrees, as OKLCH counts them.</summary>
    private static readonly (string Name, double Until)[] Hues =
    [
        ("red", 40), ("orange", 76), ("yellow", 116), ("green", 166), ("teal", 224), ("blue", 284), ("purple", 326), ("pink", 368)
    ];

    /// <summary>Below this chroma a color looks gray, black or white.</summary>
    private const double Colorless = 0.03;

    public static IReadOnlyList<string> All { get; } = [.. Hues.Select(hue => hue.Name), Gray];

    /// <summary>The family of a stored color (<see cref="TitleColor"/>), or null for none.</summary>
    public static string? Of(string color)
    {
        if (color.Length != TitleColor.Length) return null;
        var (r, g, b) = (Linear(color, 1), Linear(color, 3), Linear(color, 5));
        // Linear sRGB to OKLab (Björn Ottosson, 2020), where equal steps look equal and a hue keeps its name when it gets darker.
        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        var greenToRed = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s;
        var blueToYellow = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s;
        if (Math.Sqrt(greenToRed * greenToRed + blueToYellow * blueToYellow) < Colorless) return Gray;
        var hue = Math.Atan2(blueToYellow, greenToRed) * 180 / Math.PI;
        // Pink goes over the start of the circle, to 8 degrees.
        if (hue < 8) hue += 360;
        return Hues.First(family => hue < family.Until).Name;
    }

    private static double Linear(string color, int at)
    {
        var value = Convert.ToInt32(color.Substring(at, 2), 16) / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
