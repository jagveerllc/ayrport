using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.Plays;

/// <summary>A player's launch that was just redeemed, or a poem, graphic or track that was opened (<see cref="CountOpenCommand"/>).</summary>
/// <param name="LaunchId">A new id where there is no launch.</param>
public sealed record StartedPlay(Guid LaunchId, Guid GameId, Guid ReleaseId, string? Subject, DateTimeOffset At)
{
    public string? Source { get; init; }
    public string? Device { get; init; }

    /// <summary>It goes into the person's "Recently played".</summary>
    public bool Recent { get; init; } = true;
}

/// <summary>
/// Counts player ticket redemptions on the launch origin and opened works, excluding publisher previews.
/// Per game and UTC day it keeps the plays, the signed-in ones and the distinct signed-in
/// players (deduplicated through a hash of their subject kept for <see cref="PlayStats.PlayerDays"/> days); per
/// play, what <see cref="ReportPlayCommand"/> says about it, without who played; per signed-in player, the games they
/// played and when last (their "Recently played", erased with their data).
/// Recording never fails a play: a failure is logged and the game starts anyway.
/// </summary>
public interface IPlayRecorder
{
    Task RecordAsync(StartedPlay play, CancellationToken ct = default);

    /// <summary>
    /// Adds what the player page reports to the play, while its session lasts, and only for a launch of the report's
    /// game that is a play and was made by the report's subject (or anonymously). Anything else changes nothing.
    /// </summary>
    Task ReportAsync(ReportPlayCommand report, CancellationToken ct = default);
}

/// <summary>A game the player played, and when they last started it.</summary>
public sealed record RecentPlay(Guid GameId, DateTimeOffset LastPlayedAt);

/// <summary>
/// <c>GET /api/me/recent-games</c>: the games the signed-in player started most recently that they may still play,
/// newest first, as catalog cards (logo and cover). Null for an anonymous caller.
/// </summary>
public sealed record ListRecentGamesQuery(string? Subject) : IRequest<IReadOnlyList<RecentGameView>?>;

/// <summary>A recently played game's card, and when the player last started it.</summary>
public sealed record RecentGameView(GameCardView Game, DateTimeOffset LastPlayedAt);

public sealed class ListRecentGamesQueryHandler(
    IPlayStatsStore stats, GameReadService access, IGameMediaRepository media, IGameLikes likes, TimeProvider clock)
    : IRequestHandler<ListRecentGamesQuery, IReadOnlyList<RecentGameView>?>
{
    public async Task<IReadOnlyList<RecentGameView>?> Handle(ListRecentGamesQuery request,
        CancellationToken cancellationToken)
    {
        if (request.Subject is null)
            return null;
        var recent = await stats.RecentAsync(request.Subject, PlayStats.MaxRecent, cancellationToken);
        // The same check as the game's page: a game they may no longer play isn't offered again.
        var reads = await access.ReadPlayableAsync(recent.Select(play => play.GameId).ToList(), request.Subject,
            PlayStats.MaxRecent,
            ListCatalogQuery.Budget, game => game.Kind == Publishing.PublicationKinds.Game, cancellationToken);
        var playable = reads.Select(read => (Play: recent.First(play => play.GameId == read.Game!.Access.Id),
            Game: read.Game!,
            IsPublic: GameMediaAccess.IsPublic(read, clock.GetUtcNow()))).ToList();
        if (playable.Count == 0)
            return [];
        var ids = playable.Select(p => p.Game.Access.Id).ToList();
        var images = await media.ListLiveAsync(ids, cancellationToken);
        var counts = await likes.CountAsync(ids, cancellationToken);
        return playable.Select(p => new RecentGameView(GameCardView.Of(p.Game, GameMediaViews.Game(
            images[p.Game.Access.Id],
            (image, rendition) => GameMediaViews.PlayerUrl(p.Game.Access.Id, image.Id, rendition, false),
            p.IsPublic, galleryLimit: 1), counts.GetValueOrDefault(p.Game.Access.Id)), p.Play.LastPlayedAt)).ToList();
    }
}
