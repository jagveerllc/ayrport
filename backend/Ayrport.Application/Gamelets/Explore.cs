using System.Buffers.Binary;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime.Accounts;
using MediatR;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Discussion;
using Ayrport.Application.Delivery;
using Ayrport.Application.Media;
using Ayrport.Domain.Access;
using Ayrport.Application.Publishing;

namespace Ayrport.Application.Gamelets;

public sealed record Engagement(long Plays, int Likes, int Comments);

/// <summary>
/// One card of the feed: a game's challenge, a story's scene, or a poem, graphic or track itself, whose page has the rest.
/// </summary>
/// <param name="GameletId">The challenge or scene. Null for a poem, graphic or track, which have none.</param>
/// <param name="RevisionId">What is live now: the scene's revision, or the work's release.</param>
/// <param name="DurationSeconds">For a track its sample's, or all of it without one. Zero for a poem and a graphic.</param>
/// <param name="Entry">How a scene starts: <c>project</c> or <c>excerpt</c>. Null without one.</param>
/// <param name="Author">Whom a poem, graphic or track names itself. Null for the others.</param>
/// <param name="Color">What the title's page stands on (<see cref="TitleColor"/>). Null for none.</param>
/// <param name="RequiresAcknowledgement">It has mature themes, and this person hasn't chosen to see it yet: the card has only its name
/// and <paramref name="ContentNotes"/>.</param>
public sealed record ExploreCard(Guid GameId, Guid? GameletId, Guid RevisionId, string Kind, string Slug, string Title,
    string Objective, int DurationSeconds, string GameTitle, string GameSlug, MediaImageView? Cover,
    Engagement Counts, bool? Liked, string? AchievementId, bool DiscussionEnabled, bool Completed, string? Entry,
    bool WarmupAllowed = true, string? Author = null, string? Color = null, bool ForEveryone = false,
    bool RequiresAcknowledgement = false, string? ContentNotes = null, PartForSale? Purchase = null, string? RemixCredit = null,
    string? Mode = null, string? RouteId = null);

/// <summary>
/// The feed's orders (<c>?sort=</c>). In each the kinds take turns, every start is a new shuffle, and one card in five is drawn as in
/// <see cref="Random"/>, so that nothing is out of reach.
/// </summary>
public static class FeedSorts
{
    /// <summary>Every title is as likely as any other (the default).</summary>
    public const string Random = "random";

    /// <summary>What was liked and played most in the last seven days.</summary>
    public const string Trending = "trending";

    /// <summary>New titles, and those that few people have found.</summary>
    public const string Experimental = "experimental";

    /// <summary>
    /// What resembles the titles that this person liked, saved, played and won, and what comes from the people they follow. As
    /// <see cref="Trending"/> for a visitor, and until there is enough to go by.
    /// </summary>
    public const string Personalized = "personalized";

    public static readonly IReadOnlyList<string> All = [Random, Trending, Experimental, Personalized];
}

/// <summary>What the feed can leave out for a signed-in person (<c>?hide=</c>).</summary>
public static class FeedHides
{
    /// <summary>The cards they have seen (<see cref="MarkCardSeenCommand"/>).</summary>
    public const string Seen = "seen";

    /// <summary>The challenges they have won.</summary>
    public const string Won = "won";

    public static readonly IReadOnlyList<string> All = [Seen, Won];
}

/// <summary>
/// <c>GET /api/explore</c>: the feed, or with <paramref name="GameId"/> all that it may show of one title. Null for a cursor, limit, kind
/// or order that it doesn't know, and for a title that isn't in it.
/// </summary>
/// <param name="Kinds">Only these kinds of titles. Null for every kind that this instance lists.</param>
/// <param name="Sort">One of <see cref="FeedSorts"/>.</param>
/// <param name="IncludeMature">Also titles with mature themes. Each asks before it opens.</param>
/// <param name="Following">Only titles of the people and Teams that the person follows.</param>
/// <param name="Hide">Some of <see cref="FeedHides"/>.</param>
public sealed record ExploreQuery(string? Subject, int Limit, string? Cursor = null, IReadOnlyCollection<string>? Kinds = null,
    Guid? GameId = null, string Sort = FeedSorts.Random, bool IncludeMature = false, bool Following = false,
    IReadOnlyCollection<string>? Hide = null, bool ChallengesOnly = false) : IRequest<ListPage<ExploreCard>?>;

/// <param name="Turn">How many cards of its kind the shuffle has up to this one.</param>
/// <param name="Lane">Where the shuffle has this kind among the others.</param>
/// <param name="NativeJson">The edition of a poem, graphic or track, without its text.</param>
public sealed record ExploreCandidate(Guid GameId, string WorkspaceId, string Kind, string GameTitle, string GameSlug,
    Guid? GameletId, Guid RevisionId, string Slug, string Title, string Objective, int DurationSeconds,
    string? AchievementId, string? NativeJson, long Turn, long Lane, string Color = "",
    string Suitability = ContentRating.General, string ContentNotes = "", bool Paid = false, bool Standalone = false,
    string? Author = null, string? RemixCredit = null, string? Mode = null, string? RouteId = null);

/// <summary>
/// Where a feed continues: after <see cref="Turn"/> and <see cref="Lane"/> of the shuffle that <see cref="Seed"/> makes of what was
/// so at <see cref="At"/>. What someone sees, wins and likes on the way counts the next time, so nothing moves under them. A
/// pagination hint only. Every page independently checks publication, access and quota.
/// </summary>
public readonly record struct ShuffleCursor(long Seed, DateTimeOffset At, long Turn, long Lane)
{
    private const int Size = 4 * sizeof(long);

    /// <summary>A shuffle from its start.</summary>
    public static ShuffleCursor Start(long seed, DateTimeOffset at) => new(seed, at, 0, 0);

    /// <summary>A new shuffle without a value; null for a cursor that Ayrport didn't make.</summary>
    public static ShuffleCursor? Parse(string? value, DateTimeOffset now)
    {
        if (value is null) return Start(Random.Shared.NextInt64(), now);
        if (value.Length != 2 * Size) return null;
        Span<byte> bytes = stackalloc byte[Size];
        if (Convert.FromHexString(value, bytes, out _, out _) != System.Buffers.OperationStatus.Done) return null;
        long Read(ReadOnlySpan<byte> from, int part) => BinaryPrimitives.ReadInt64BigEndian(from[(part * sizeof(long))..]);
        var (at, turn) = (Read(bytes, 1), Read(bytes, 2));
        // A feed looks back a week from it.
        return at < TimeSpan.TicksPerDay * 7 || at > now.UtcTicks || turn < 0 ? null
            : new(Read(bytes, 0), new DateTimeOffset(at, TimeSpan.Zero), turn, Read(bytes, 3));
    }

    public string Encode()
    {
        Span<byte> bytes = stackalloc byte[Size];
        BinaryPrimitives.WriteInt64BigEndian(bytes, Seed);
        BinaryPrimitives.WriteInt64BigEndian(bytes[8..], At.UtcTicks);
        BinaryPrimitives.WriteInt64BigEndian(bytes[16..], Turn);
        BinaryPrimitives.WriteInt64BigEndian(bytes[24..], Lane);
        return Convert.ToHexStringLower(bytes);
    }
}

/// <summary>What a feed is made of. <see cref="Taste"/> is only for <see cref="FeedSorts.Personalized"/>.</summary>
public sealed record FeedSelection(IReadOnlyCollection<string> Kinds, Guid? GameId, string? Viewer, string Sort, bool IncludeMature,
    bool Following, bool HideSeen, bool HideWon, IReadOnlyDictionary<Guid, double> Taste,
    bool ChallengesOnly = false);

public interface IExploreSelector
{
    /// <summary>The cards after <paramref name="cursor"/>, of one title or of all.</summary>
    Task<IReadOnlyList<ExploreCandidate>> SelectAsync(FeedSelection feed, ShuffleCursor cursor, int take, CancellationToken ct);
}

/// <summary>What a person is likely to enjoy, from what Ayrport keeps for them anyway.</summary>
public interface IFeedTaste
{
    /// <summary>
    /// The titles that suit them, each with how well, up to 1. Without those they know already, and empty while there is too little
    /// to go by.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, double>> ReadAsync(string viewer, DateTimeOffset at, CancellationToken ct);
}

public interface IExploreViewerStore
{
    Task<(HashSet<Guid> Liked, HashSet<Guid> Completed)> StateAsync(string subject, Guid[] games, Guid[] gamelets,
        CancellationToken ct);
}

public sealed class ExploreHandler(IExploreSelector selector, IExploreViewerStore viewers,
    IWorkspaceEntitlements entitlements, IMakers makers, IWorkspaceDeliveryUsage usage, GameReadService access,
    IGameMediaRepository media, IGameLikes likes, IDiscussionStats discussions, TimeProvider clock, StoryOptions stories,
    CatalogOptions catalog, IFeedTaste taste, INoticeConfirmations notices, Purchases? purchases = null,
    CreatorMarket? market = null)
    : IRequestHandler<ExploreQuery, ListPage<ExploreCard>?>
{
    /// <summary>A card that can be shown, with the edition of a poem, graphic or track.</summary>
    private sealed record Pick(ExploreCandidate Row, NativeEdition? Edition, bool Warmup, bool ForEveryone, bool SmallCover);

    public async Task<ListPage<ExploreCard>?> Handle(ExploreQuery query, CancellationToken ct)
    {
        if (query.Limit is < 1 or > 20 || ShuffleCursor.Parse(query.Cursor, clock.GetUtcNow()) is not { } cursor ||
            query.Kinds?.All(CatalogOptions.Known) == false || !FeedSorts.All.Contains(query.Sort) ||
            query.Hide?.All(FeedHides.All.Contains) == false) return null;
        // A story joins with its approved scenes, so it also needs those.
        var kinds = catalog.EnabledKinds.Where(kind => query.Kinds?.Contains(kind) != false &&
            catalog.Discoverable(kind, stories) && (kind != PublicationKinds.Story || stories.Excerpts)).ToArray();
        var paid = false;
        if (query.GameId is { } id)
        {
            // Also before its notice was confirmed: its cards then say no more than that.
            var read = await access.ReadNoticeAsync(id, query.Subject, ct);
            if (read.Game?.Access.Audience != GameAudience.Public || !kinds.Contains(read.Game.Kind)) return null;
            paid = access.Paid(read.Game);
        }
        if (kinds.Length == 0) return new([], null);
        var feed = new FeedSelection(kinds, query.GameId, query.Subject, query.Sort, query.IncludeMature || query.GameId is not null,
            query.Following, query.Hide?.Contains(FeedHides.Seen) == true, query.Hide?.Contains(FeedHides.Won) == true,
            query is { Sort: FeedSorts.Personalized, Subject: { } viewer } ? await taste.ReadAsync(viewer, cursor.At, ct)
                : new Dictionary<Guid, double>(), query.ChallengesOnly);
        var (picks, next) = await PicksAsync(query, feed, cursor, ct);
        if (paid && picks.Count == 0) return null;
        return new(picks.Count == 0 ? [] : await CardsAsync(picks, query.Subject, ct), next?.Encode());
    }

    /// <summary>One page, and where the next one starts, past offline and over-budget publishers. A page can be empty and still continue.</summary>
    private async Task<(List<Pick> Picks, ShuffleCursor? Next)> PicksAsync(ExploreQuery query, FeedSelection feed, ShuffleCursor after,
        CancellationToken ct)
    {
        const int chunk = 64;
        var picks = new List<Pick>(query.Limit);
        for (var batch = 0; batch < 4; batch++)
        {
            var candidates = await selector.SelectAsync(feed, after, chunk, ct);
            if (candidates.Count == 0) return (picks, null);
            var workspaces = candidates.Select(c => c.WorkspaceId).Distinct().ToArray();
            var grants = await entitlements.GetManyAsync(workspaces, ct);
            var seen = await makers.FindAsync(workspaces, query.Subject, ct);
            var now = clock.GetUtcNow();
            var used = await usage.GetManyAsync(workspaces, ct);
            foreach (var row in candidates)
            {
                var spent = used.GetValueOrDefault(row.WorkspaceId);
                var edition = NativeEdition.Read(row.NativeJson);
                var paid = row.Paid || purchases.Sells(row.GameId);
                var smallCover = paid && !(row.Paid && edition is { FreeGraphic: true });
                if (paid) edition = edition?.Unbought(row.Paid);
                if (grants.GetValueOrDefault(row.WorkspaceId) is { } grant && grant.WorkspaceId == row.WorkspaceId &&
                    grant.IsActiveAt(now) && seen.ContainsKey(row.WorkspaceId) && grant.HasDeliveryLeft(spent) &&
                    (edition is not null || !PublicationKinds.IsNative(row.Kind)) &&
                    (!paid || row.RemixCredit is null && HasPreview(row, edition)))
                {
                    if (picks.Count == query.Limit) return (picks, after);
                    picks.Add(new(row, edition, DeliveryBudget.AllowWarmup(spent, grant.DeliveryLimitMb, stories.DisableWarmup),
                        seen[row.WorkspaceId].ForEveryone && !(paid && row.Kind == PublicationKinds.Image), smallCover));
                }
                after = after with { Turn = row.Turn, Lane = row.Lane };
            }
            if (candidates.Count < chunk) return (picks, null);
        }
        return (picks, after);
    }

    private static bool HasPreview(ExploreCandidate row, NativeEdition? edition) => row.Kind switch
    {
        PublicationKinds.Game or PublicationKinds.Story => row.Standalone,
        PublicationKinds.Poem => !string.IsNullOrWhiteSpace(edition?.Excerpt),
        PublicationKinds.Track => edition?.ClipAudioId is not null,
        PublicationKinds.Image => edition?.Images.Length > 0,
        _ => false
    };

    private async Task<ExploreCard[]> CardsAsync(List<Pick> picks, string? subject, CancellationToken ct)
    {
        var works = picks.Where(p => p.Edition is not null).Select(p => p.Row.GameId).ToArray();
        var titles = picks.Select(p => p.Row.GameId).Distinct().ToArray();
        var scenes = picks.Select(p => p.Row.GameletId).OfType<Guid>().ToArray();
        var prices = await purchases.UnboughtAsync(picks.Where(p =>
            new ContentRating(p.Row.Suitability, p.Row.ContentNotes).NoticeVersion() is not { } notice ||
            notices.Confirmed(p.Row.GameId, notice, subject)).Select(p => p.Row.GameId), subject, ct, market, access: access);
        var pictures = await media.ListLiveAsync(titles.Except(works).ToArray(), ct);
        var graphics = await media.ListReadyAsync(works, ct);
        var totals = await likes.CountAsync(titles, ct);
        var comments = await discussions.GetAsync(titles, subject, ct);
        var viewer = subject is null ? default : await viewers.StateAsync(subject, titles, scenes, ct);
        return picks.Select(pick =>
        {
            var (row, edition, warmup, forEveryone, smallCover) = pick;
            var rating = new ContentRating(row.Suitability, row.ContentNotes);
            if (rating.NoticeVersion() is { } notice && !notices.Confirmed(row.GameId, notice, subject))
                return new ExploreCard(row.GameId, row.GameletId, row.RevisionId, row.Kind, row.GameSlug, row.GameTitle, "", 0, row.GameTitle,
                    row.GameSlug, null, new(0, 0, 0), null, null, false, false, null, WarmupAllowed: false,
                    RequiresAcknowledgement: true, ContentNotes: rating.Notes);
            var isPublic = forEveryone && !rating.IsMature;
            var covers = GameMediaViews.Game(pictures.GetValueOrDefault(row.GameId),
                (image, rendition) => GameMediaViews.PlayerUrl(row.GameId, image.Id, rendition, false), isPublic, 1);
            var counts = totals.GetValueOrDefault(row.GameId) ?? GameCounts.None;
            var discussion = comments.GetValueOrDefault(row.GameId);
            var price = prices.GetValueOrDefault(row.GameId);
            return new ExploreCard(row.GameId, row.GameletId, row.RevisionId, row.Kind, row.Slug, row.Title, row.Objective,
                edition is null ? row.DurationSeconds : edition.ClipDurationSeconds ?? edition.DurationSeconds ?? 0,
                row.GameTitle, row.GameSlug,
                edition is null ? covers.Gallery.FirstOrDefault() ?? covers.Logo
                    : Cover(row, edition, graphics.GetValueOrDefault(row.GameId), isPublic, smallCover),
                new(counts.Plays, counts.Likes, discussion?.Comments ?? 0), viewer.Liked?.Contains(row.GameId), row.AchievementId,
                // The page of a poem, graphic or track has no comments either.
                price is null && edition is null && (discussion?.Enabled ?? true),
                row.Kind == PublicationKinds.Game && row.Mode is null or "challenge" &&
                    viewer.Completed?.Contains(row.GameletId!.Value) == true,
                row.Kind switch { PublicationKinds.Game => "project", PublicationKinds.Story => "excerpt", _ => null }, warmup,
                edition is null ? null : row.Author, TitleColor.Shown(row.Color), isPublic, Purchase: price, RemixCredit: row.RemixCredit,
                Mode: row.Mode, RouteId: row.Mode == "continue" ? row.RouteId : null);
        }).ToArray();
    }

    private static MediaImageView? Cover(ExploreCandidate row, NativeEdition edition, IReadOnlyList<GameMediaItem>? images,
        bool isPublic, bool smallCover)
    {
        if (edition.Images.ElementAtOrDefault(edition.CoverIndex) is not { } cover ||
            images?.FirstOrDefault(image => image.Id == cover.Id) is not { } image) return null;
        // The words are the edition's, and a work's address knows no thumbnails.
        var view = GameMediaViews.Image(image with
            {
                AltText = cover.AltText, Caption = cover.Caption, Renditions = [.. image.Renditions.Where(r => r.Name != "thumb")]
            }, rendition => $"/api/works/{row.GameId}/images/{cover.Id}/{rendition}?releaseId={row.RevisionId}", isPublic);
        if (!smallCover) return view;
        return view.Renditions.TryGetValue("preview", out var preview)
            ? view with { Renditions = new Dictionary<string, RenditionView> { ["preview"] = preview, ["full"] = preview } }
            : null;
    }
}

/// <summary>The same challenge for everybody during one day (UTC): the first card of that day's own shuffle.</summary>
public sealed record DailyChallengeQuery(string? Subject) : IRequest<DailyChallenge>;

/// <param name="Challenge">Null while no game has a challenge to play.</param>
public sealed record DailyChallenge(DateOnly Day, ExploreCard? Challenge);

public sealed class DailyChallengeHandler(ISender sender, TimeProvider clock)
    : IRequestHandler<DailyChallengeQuery, DailyChallenge>
{
    public async Task<DailyChallenge> Handle(DailyChallengeQuery query, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        var shuffle = ShuffleCursor.Start(day.DayNumber, now).Encode();
        var page = await sender.Send(new ExploreQuery(query.Subject, 1, shuffle, [PublicationKinds.Game],
            ChallengesOnly: true), ct);
        return new(day, page?.Items.FirstOrDefault());
    }
}
