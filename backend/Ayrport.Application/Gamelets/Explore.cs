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
public sealed record ExploreCard(Guid GameId, Guid? GameletId, Guid RevisionId, string Kind, string Slug, string Title,
    string Objective, int DurationSeconds, string GameTitle, string GameSlug, MediaImageView? Cover,
    Engagement Counts, bool? Liked, string? AchievementId, bool DiscussionEnabled, bool Completed, string? Entry,
    bool WarmupAllowed = true, string? Author = null, string? Color = null, bool ForEveryone = false);

/// <summary>
/// <c>GET /api/explore</c>: the feed, or with <paramref name="GameId"/> all that it may show of one title. Null for a cursor, limit or
/// kind that it doesn't know, and for a title that isn't in it.
/// </summary>
/// <param name="Kinds">Only these kinds of titles. Null for every kind that this instance lists.</param>
public sealed record ExploreQuery(string? Subject, int Limit, string? Cursor = null, IReadOnlyCollection<string>? Kinds = null,
    Guid? GameId = null) : IRequest<ListPage<ExploreCard>?>;

/// <param name="Turn">How many cards of its kind the shuffle has up to this one.</param>
/// <param name="Lane">Where the shuffle has this kind among the others.</param>
/// <param name="NativeJson">The edition of a poem, graphic or track, without its text.</param>
public sealed record ExploreCandidate(Guid GameId, string WorkspaceId, string Kind, string GameTitle, string GameSlug,
    Guid? GameletId, Guid RevisionId, string Slug, string Title, string Objective, int DurationSeconds,
    string? AchievementId, string? NativeJson, long Turn, long Lane, string Color = "");

/// <summary>
/// Where a feed continues: after <see cref="Turn"/> and <see cref="Lane"/> of the shuffle that <see cref="Seed"/> makes. A
/// pagination hint only. Every page independently checks publication, access and quota.
/// </summary>
public readonly record struct ShuffleCursor(long Seed, long Turn, long Lane)
{
    private const int Size = 3 * sizeof(long);

    /// <summary>A shuffle from its start.</summary>
    public static ShuffleCursor Start(long seed) => new(seed, 0, 0);

    /// <summary>A new shuffle without a value; null for a cursor that Ayrport didn't make.</summary>
    public static ShuffleCursor? Parse(string? value)
    {
        if (value is null) return Start(Random.Shared.NextInt64());
        if (value.Length != 2 * Size) return null;
        Span<byte> bytes = stackalloc byte[Size];
        if (Convert.FromHexString(value, bytes, out _, out _) != System.Buffers.OperationStatus.Done) return null;
        var turn = BinaryPrimitives.ReadInt64BigEndian(bytes[8..]);
        return turn < 0 ? null
            : new(BinaryPrimitives.ReadInt64BigEndian(bytes), turn, BinaryPrimitives.ReadInt64BigEndian(bytes[16..]));
    }

    public string Encode()
    {
        Span<byte> bytes = stackalloc byte[Size];
        BinaryPrimitives.WriteInt64BigEndian(bytes, Seed);
        BinaryPrimitives.WriteInt64BigEndian(bytes[8..], Turn);
        BinaryPrimitives.WriteInt64BigEndian(bytes[16..], Lane);
        return Convert.ToHexStringLower(bytes);
    }
}

public interface IExploreSelector
{
    /// <summary>The cards after <paramref name="cursor"/>, of one title or of all.</summary>
    Task<IReadOnlyList<ExploreCandidate>> SelectAsync(Guid? gameId, IReadOnlyCollection<string> kinds, ShuffleCursor cursor,
        int take, CancellationToken ct);
}

public interface IExploreViewerStore
{
    Task<(HashSet<Guid> Liked, HashSet<Guid> Completed)> StateAsync(string subject, Guid[] games, Guid[] gamelets,
        CancellationToken ct);
}

public sealed class ExploreHandler(IExploreSelector selector, IExploreViewerStore viewers,
    IWorkspaceEntitlements entitlements, IMakers makers, IWorkspaceDeliveryUsage usage, GameReadService access,
    IGameMediaRepository media, IGameLikes likes, IDiscussionStats discussions, TimeProvider clock, StoryOptions stories,
    CatalogOptions catalog, Purchases? purchases = null) : IRequestHandler<ExploreQuery, ListPage<ExploreCard>?>
{
    /// <summary>A card that can be shown, with the edition of a poem, graphic or track.</summary>
    private sealed record Pick(ExploreCandidate Row, NativeEdition? Edition, bool Warmup, bool ForEveryone);

    public async Task<ListPage<ExploreCard>?> Handle(ExploreQuery query, CancellationToken ct)
    {
        if (query.Limit is < 1 or > 20 || ShuffleCursor.Parse(query.Cursor) is not { } cursor ||
            query.Kinds?.All(CatalogOptions.Known) == false) return null;
        // A story joins with its approved scenes, so it also needs those.
        var kinds = catalog.EnabledKinds.Where(kind => query.Kinds?.Contains(kind) != false &&
            catalog.Discoverable(kind, stories) && (kind != PublicationKinds.Story || stories.Excerpts)).ToArray();
        if (query.GameId is { } id)
        {
            var read = await access.ReadAsync(id, query.Subject, false, ct);
            if (read.Game?.Access.Audience != GameAudience.Public || !kinds.Contains(read.Game.Kind) ||
                read.Game.Rating.IsMature || purchases.Sells(id)) return null;
        }
        if (kinds.Length == 0) return new([], null);
        var (picks, next) = await PicksAsync(query, kinds, cursor, ct);
        return new(picks.Count == 0 ? [] : await CardsAsync(picks, query.Subject, ct), next?.Encode());
    }

    /// <summary>One page, and where the next one starts, past offline and over-budget publishers. A page can be empty and still continue.</summary>
    private async Task<(List<Pick> Picks, ShuffleCursor? Next)> PicksAsync(ExploreQuery query, string[] kinds, ShuffleCursor after,
        CancellationToken ct)
    {
        const int chunk = 64;
        var picks = new List<Pick>(query.Limit);
        for (var batch = 0; batch < 4; batch++)
        {
            var candidates = await selector.SelectAsync(query.GameId, kinds, after, chunk, ct);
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
                if (grants.GetValueOrDefault(row.WorkspaceId) is { } grant && grant.WorkspaceId == row.WorkspaceId &&
                    grant.IsActiveAt(now) && seen.ContainsKey(row.WorkspaceId) && grant.HasDeliveryLeft(spent) &&
                    (edition is not null || !PublicationKinds.IsNative(row.Kind)) &&
                    !purchases.Sells(row.GameId))
                {
                    if (picks.Count == query.Limit) return (picks, after);
                    picks.Add(new(row, edition, DeliveryBudget.AllowWarmup(spent, grant.DeliveryLimitMb, stories.DisableWarmup), seen[row.WorkspaceId].ForEveryone));
                }
                after = after with { Turn = row.Turn, Lane = row.Lane };
            }
            if (candidates.Count < chunk) return (picks, null);
        }
        return (picks, after);
    }

    private async Task<ExploreCard[]> CardsAsync(List<Pick> picks, string? subject, CancellationToken ct)
    {
        var works = picks.Where(p => p.Edition is not null).Select(p => p.Row.GameId).ToArray();
        var titles = picks.Select(p => p.Row.GameId).Distinct().ToArray();
        var scenes = picks.Select(p => p.Row.GameletId).OfType<Guid>().ToArray();
        var pictures = await media.ListLiveAsync(titles.Except(works).ToArray(), ct);
        var graphics = await media.ListReadyAsync(works, ct);
        var totals = await likes.CountAsync(titles, ct);
        var comments = await discussions.GetAsync(titles, subject, ct);
        var viewer = subject is null ? default : await viewers.StateAsync(subject, titles, scenes, ct);
        return picks.Select(pick =>
        {
            var (row, edition, warmup, isPublic) = pick;
            var covers = GameMediaViews.Game(pictures.GetValueOrDefault(row.GameId),
                (image, rendition) => GameMediaViews.PlayerUrl(row.GameId, image.Id, rendition, false), isPublic, 1);
            var counts = totals.GetValueOrDefault(row.GameId) ?? GameCounts.None;
            var discussion = comments.GetValueOrDefault(row.GameId);
            return new ExploreCard(row.GameId, row.GameletId, row.RevisionId, row.Kind, row.Slug, row.Title, row.Objective,
                edition is null ? row.DurationSeconds : edition.ClipDurationSeconds ?? edition.DurationSeconds ?? 0,
                row.GameTitle, row.GameSlug,
                edition is null ? covers.Gallery.FirstOrDefault() ?? covers.Logo
                    : Cover(row, edition, graphics.GetValueOrDefault(row.GameId), isPublic),
                new(counts.Plays, counts.Likes, discussion?.Comments ?? 0), viewer.Liked?.Contains(row.GameId), row.AchievementId,
                // The page of a poem, graphic or track has no comments either.
                edition is null && (discussion?.Enabled ?? true),
                row.Kind == PublicationKinds.Game && viewer.Completed?.Contains(row.GameletId!.Value) == true,
                row.Kind switch { PublicationKinds.Game => "project", PublicationKinds.Story => "excerpt", _ => null }, warmup,
                edition?.Author, TitleColor.Shown(row.Color), isPublic);
        }).ToArray();
    }

    private static MediaImageView? Cover(ExploreCandidate row, NativeEdition edition, IReadOnlyList<GameMediaItem>? images, bool isPublic)
    {
        if (edition.Images.ElementAtOrDefault(edition.CoverIndex) is not { } cover ||
            images?.FirstOrDefault(image => image.Id == cover.Id) is not { } image) return null;
        // The words are the edition's, and a work's address knows no thumbnails.
        return GameMediaViews.Image(image with
            {
                AltText = cover.AltText, Caption = cover.Caption, Renditions = [.. image.Renditions.Where(r => r.Name != "thumb")]
            }, rendition => $"/api/works/{row.GameId}/images/{cover.Id}/{rendition}?releaseId={row.RevisionId}", isPublic);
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
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var shuffle = ShuffleCursor.Start(day.DayNumber).Encode();
        var page = await sender.Send(new ExploreQuery(query.Subject, 1, shuffle, [PublicationKinds.Game]), ct);
        return new(day, page?.Items.FirstOrDefault());
    }
}
