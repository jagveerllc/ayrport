using System.Buffers.Binary;
using Jagveer.Platform.Contracts;
using Jagveer.Platform.Runtime.Accounts;
using Jagveer.Platform.Runtime.Profiles;
using MediatR;
using Ayrport.Application.Access;
using Ayrport.Application.Common;
using Ayrport.Application.Discussion;
using Ayrport.Application.Delivery;
using Ayrport.Application.Media;
using Ayrport.Domain.Access;
using Ayrport.Application.Publishing;

namespace Ayrport.Application.Previews;

public sealed record ExploreOptions(bool DisableWarmup);

public sealed record Engagement(long Plays, int Likes, int Comments);

/// <summary>
/// A preview of a title's active version, with what its file says about it and the title. Before somebody agreed to see a title with
/// mature themes, it has only the title's name and what to know about it.
/// </summary>
/// <param name="PreviewId">The key for what was seen and won. <paramref name="Preview"/> is its name in the file.</param>
/// <param name="Seconds">How long it takes about.</param>
/// <param name="ContinueAt">The chapter that goes on where an excerpt ends.</param>
public sealed record ExploreCard(Guid WorkId, Guid PreviewId, string Preview, string Mode, string Title, string Objective, int Seconds,
    string? ContinueAt, string WorkTitle, string WorkSlug, ProfileSummary? Maker, IReadOnlyList<WorkCreator> Creators, ContentRating Content,
    WorkAccessibility? Accessibility, IReadOnlyList<string> Requires, MediaImageView? Cover, Engagement Counts, bool? Liked,
    bool DiscussionEnabled, bool Completed, bool WarmupAllowed, bool ForEveryone, bool RequiresAcknowledgement = false,
    PartForSale? Purchase = null, string? RemixCredit = null)
{
    /// <summary>The language of the texts, which are all from the file.</summary>
    public required string Language { get; init; }
}

/// <summary>
/// The feed's orders (<c>?sort=</c>). Every start is a new shuffle, and one card in five is drawn as in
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
/// <c>GET /api/explore</c>: the feed, or with <paramref name="WorkId"/> all that it may show of one title. Null for a cursor, limit, kind
/// or order that it doesn't know, and for a title that isn't in it.
/// </summary>
/// <param name="Sort">One of <see cref="FeedSorts"/>.</param>
/// <param name="IncludeMature">Also titles with mature themes. Each asks before it opens.</param>
/// <param name="Following">Only titles of the people and Teams that the person follows.</param>
/// <param name="Hide">Some of <see cref="FeedHides"/>.</param>
public sealed record ExploreQuery(string? Subject, int Limit, string? Cursor = null,
    Guid? WorkId = null, string Sort = FeedSorts.Random, bool IncludeMature = false, bool Following = false,
    IReadOnlyCollection<string>? Hide = null, bool ChallengesOnly = false) : IRequest<ListPage<ExploreCard>?>;

/// <summary>A preview from the shuffle.</summary>
public sealed record ExploreCandidate(Guid WorkId, string WorkspaceId, string WorkTitle, string WorkSlug, Guid ReleaseId,
    Guid PreviewId, string Preview, ContentRating Content, long Turn, bool Paid = false, string? RemixCredit = null);

/// <summary>
/// Where a feed continues: after <see cref="Turn"/> of the shuffle that <see cref="Seed"/> makes of what was
/// so at <see cref="At"/>. What someone sees, wins and likes on the way counts the next time, so nothing moves under them. A
/// pagination hint only. Every page independently checks publication, access and quota.
/// </summary>
public readonly record struct ShuffleCursor(long Seed, DateTimeOffset At, long Turn)
{
    private const int Size = 3 * sizeof(long);

    /// <summary>A shuffle from its start.</summary>
    public static ShuffleCursor Start(long seed, DateTimeOffset at) => new(seed, at, 0);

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
            : new(Read(bytes, 0), new DateTimeOffset(at, TimeSpan.Zero), turn);
    }

    public string Encode()
    {
        Span<byte> bytes = stackalloc byte[Size];
        BinaryPrimitives.WriteInt64BigEndian(bytes, Seed);
        BinaryPrimitives.WriteInt64BigEndian(bytes[8..], At.UtcTicks);
        BinaryPrimitives.WriteInt64BigEndian(bytes[16..], Turn);
        return Convert.ToHexStringLower(bytes);
    }
}

/// <summary>What a feed is made of. <see cref="Taste"/> is only for <see cref="FeedSorts.Personalized"/>.</summary>
public sealed record FeedSelection(Guid? WorkId, string? Viewer, string Sort, bool IncludeMature,
    bool Following, bool HideSeen, bool HideWon, IReadOnlyDictionary<Guid, double> Taste,
    bool ChallengesOnly = false);

public interface IExploreSelector
{
    /// <summary>The cards after <paramref name="cursor"/>, of one title or of all.</summary>
    Task<IReadOnlyList<ExploreCandidate>> SelectAsync(FeedSelection feed, ShuffleCursor cursor, int take, CancellationToken ct);

    /// <summary>What these versions say about themselves, by their id.</summary>
    Task<IReadOnlyDictionary<Guid, WorkContents>> ReadAsync(IReadOnlyCollection<Guid> releases, CancellationToken ct);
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
    Task<(HashSet<Guid> Liked, HashSet<Guid> Completed)> StateAsync(string subject, Guid[] works, Guid[] previews,
        CancellationToken ct);
}

public sealed class ExploreHandler(IExploreSelector selector, IExploreViewerStore viewers,
    IWorkspaceEntitlements entitlements, IMakers makers, IWorkspaceDeliveryUsage usage, WorkReadService access,
    IWorkMediaRepository media, IWorkLikes likes, IDiscussionStats discussions, TimeProvider clock, ExploreOptions options,
    IFeedTaste taste, INoticeConfirmations notices, Purchases? purchases = null,
    CreatorMarket? market = null)
    : IRequestHandler<ExploreQuery, ListPage<ExploreCard>?>
{
    private sealed record Pick(ExploreCandidate Row, bool Warmup, Maker Maker);

    public async Task<ListPage<ExploreCard>?> Handle(ExploreQuery query, CancellationToken ct)
    {
        if (query.Limit is < 1 or > 20 || ShuffleCursor.Parse(query.Cursor, clock.GetUtcNow()) is not { } cursor ||
            !FeedSorts.All.Contains(query.Sort) ||
            query.Hide?.All(FeedHides.All.Contains) == false) return null;
        var paid = false;
        if (query.WorkId is { } id)
        {
            // Also before its notice was confirmed: its cards then say no more than that.
            var read = await access.ReadNoticeAsync(id, query.Subject, ct);
            if (read.Work?.Access.Audience != WorkAudience.Public) return null;
            paid = access.Paid(read.Work);
        }
        var feed = new FeedSelection(query.WorkId, query.Subject, query.Sort, query.IncludeMature || query.WorkId is not null,
            query.Following, query.Hide?.Contains(FeedHides.Seen) == true, query.Hide?.Contains(FeedHides.Won) == true,
            query is { Sort: FeedSorts.Personalized, Subject: { } viewer } ? await taste.ReadAsync(viewer, cursor.At, ct)
                : new Dictionary<Guid, double>(), query.ChallengesOnly);
        // A title's own come all together and in the order of its file, which is its maker's.
        var alone = query.WorkId is not null;
        var (picks, next) = await PicksAsync(alone ? query with { Limit = int.MaxValue } : query, feed, cursor, ct);
        if (paid && picks.Count == 0) return null;
        return new(picks.Count == 0 ? [] : await CardsAsync(picks, query.Subject, alone, ct), next?.Encode());
    }

    /// <summary>One page, and where the next one starts, past offline and over-budget publishers. A page can be empty and still continue.</summary>
    private async Task<(List<Pick> Picks, ShuffleCursor? Next)> PicksAsync(ExploreQuery query, FeedSelection feed, ShuffleCursor after,
        CancellationToken ct)
    {
        const int chunk = 64;
        var picks = new List<Pick>();
        for (var batch = 0; batch < 4; batch++)
        {
            var candidates = await selector.SelectAsync(feed, after, chunk, ct);
            if (candidates.Count == 0) return (picks, null);
            var workspaces = candidates.Select(c => c.WorkspaceId).Distinct().ToArray();
            var grants = await entitlements.GetManyAsync(workspaces, ct);
            var seen = await makers.FindAsync(workspaces, query.Subject, ct);
            var now = clock.GetUtcNow();
            var used = await usage.GetManyAsync(workspaces, ct);
            bool Sold(ExploreCandidate row) => row.Paid || purchases.Sells(row.WorkId);
            var free = market is null ? new HashSet<Guid>()
                : await market.Bindings.WithFreePreviewsAsync([.. candidates.Where(Sold).Select(c => c.ReleaseId).Distinct()], ct);
            foreach (var row in candidates)
            {
                var spent = used.GetValueOrDefault(row.WorkspaceId);
                if (grants.GetValueOrDefault(row.WorkspaceId) is { } grant && grant.WorkspaceId == row.WorkspaceId &&
                    grant.IsActiveAt(now) && seen.TryGetValue(row.WorkspaceId, out var maker) && grant.HasDeliveryLeft(spent) &&
                    (!Sold(row) || free.Contains(row.ReleaseId) && row.RemixCredit is null))
                {
                    if (picks.Count == query.Limit) return (picks, after);
                    picks.Add(new(row, DeliveryBudget.AllowWarmup(spent, grant.DeliveryLimitMb, options.DisableWarmup),
                        maker));
                }
                after = after with { Turn = row.Turn };
            }
            if (candidates.Count < chunk) return (picks, null);
        }
        return (picks, after);
    }

    private async Task<ExploreCard[]> CardsAsync(List<Pick> picks, string? subject, bool inOrder, CancellationToken ct)
    {
        bool Warns(ExploreCandidate row) =>
            row.Content.NoticeVersion() is { } notice && !notices.Confirmed(row.WorkId, notice, subject);
        var titles = picks.Select(p => p.Row.WorkId).Distinct().ToArray();
        var versions = await selector.ReadAsync(picks.Select(p => p.Row.ReleaseId).Distinct().ToArray(), ct);
        if (inOrder)
            picks = [.. picks.OrderBy(p => versions.GetValueOrDefault(p.Row.ReleaseId)?.Previews
                .TakeWhile(one => one.Id != p.Row.Preview).Count())];
        var prices = await purchases.UnboughtAsync(picks.Where(p => !Warns(p.Row)).Select(p => p.Row.WorkId), subject, ct, market,
            access: access);
        var pictures = await media.ListShownAsync(titles, ct);
        var totals = await likes.CountAsync(titles, ct);
        var comments = await discussions.GetAsync(titles, subject, ct);
        var viewer = subject is null ? default : await viewers.StateAsync(subject, titles, [.. picks.Select(p => p.Row.PreviewId)], ct);
        var cards = new List<ExploreCard>(picks.Count);
        foreach (var (row, warmup, maker) in picks)
        {
            // Its version can go between the two questions.
            if (versions.GetValueOrDefault(row.ReleaseId) is not { } says ||
                says.Previews.FirstOrDefault(one => one.Id == row.Preview) is not { } preview) continue;
            var profile = maker.NextTo(WorkAudience.Public);
            if (Warns(row))
            {
                cards.Add(new(row.WorkId, row.PreviewId, row.Preview, preview.Mode, row.WorkTitle, "", preview.Seconds, null,
                    row.WorkTitle, row.WorkSlug, profile, [], row.Content, null, [], null, new(0, 0, 0),
                    null, DiscussionEnabled: false, Completed: false, WarmupAllowed: false, ForEveryone: false,
                    RequiresAcknowledgement: true) { Language = says.Language });
                continue;
            }
            var isPublic = maker.ForEveryone && !row.Content.IsMature;
            var covers = WorkMediaViews.Work(pictures.GetValueOrDefault(row.WorkId),
                (image, rendition) => WorkMediaViews.PlayerUrl(row.WorkId, image.Id, rendition, false), isPublic, 1);
            var counts = totals.GetValueOrDefault(row.WorkId) ?? WorkCounts.None;
            var discussion = comments.GetValueOrDefault(row.WorkId);
            var price = prices.GetValueOrDefault(row.WorkId);
            cards.Add(new(row.WorkId, row.PreviewId, row.Preview, preview.Mode, preview.Title, preview.Objective ?? "", preview.Seconds,
                preview.ContinueAt, row.WorkTitle, row.WorkSlug, profile, says.Creators, row.Content, says.Accessibility, says.Requires ?? [],
                covers.Gallery.FirstOrDefault() ?? covers.Logo, new(counts.Plays, counts.Likes, discussion?.Comments ?? 0),
                viewer.Liked?.Contains(row.WorkId), DiscussionEnabled: price is null && (discussion?.Enabled ?? true),
                Completed: preview.IsChallenge && viewer.Completed?.Contains(row.PreviewId) == true, warmup, isPublic,
                Purchase: price, RemixCredit: row.RemixCredit) { Language = says.Language });
        }
        return [.. cards];
    }
}

/// <summary>The same challenge for everybody during one day (UTC): the first card of that day's own shuffle.</summary>
public sealed record DailyChallengeQuery(string? Subject) : IRequest<DailyChallenge>;

/// <param name="Challenge">Null while no work has a challenge to play.</param>
public sealed record DailyChallenge(DateOnly Day, ExploreCard? Challenge);

public sealed class DailyChallengeHandler(ISender sender, TimeProvider clock)
    : IRequestHandler<DailyChallengeQuery, DailyChallenge>
{
    public async Task<DailyChallenge> Handle(DailyChallengeQuery query, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        var shuffle = ShuffleCursor.Start(day.DayNumber, now).Encode();
        var page = await sender.Send(new ExploreQuery(query.Subject, 1, shuffle, ChallengesOnly: true), ct);
        return new(day, page?.Items.FirstOrDefault());
    }
}
