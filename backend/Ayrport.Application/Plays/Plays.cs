using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.Plays;

/// <summary>A player's launch that was just redeemed.</summary>
/// <param name="LaunchId">A new id where there is no launch.</param>
public sealed record StartedPlay(Guid LaunchId, Guid WorkId, Guid ReleaseId, string? Subject, DateTimeOffset At)
{
    public string? Source { get; init; }
    public string? Device { get; init; }

    /// <summary>It goes into the person's "Recently played".</summary>
    public bool Recent { get; init; } = true;
}

/// <summary>
/// Counts player ticket redemptions on the launch origin and opened works, excluding publisher previews.
/// Per work and UTC day it keeps the plays, the signed-in ones and the distinct signed-in
/// players (deduplicated through a hash of their subject kept for <see cref="PlayStats.PlayerDays"/> days); per
/// play, what <see cref="ReportPlayCommand"/> says about it, without who played; per signed-in player, the works they
/// played and when last (their "Recently played", erased with their data).
/// Recording never fails a play: a failure is logged and the work starts anyway.
/// </summary>
public interface IPlayRecorder
{
    Task RecordAsync(StartedPlay play, CancellationToken ct = default);

    /// <summary>
    /// Adds what the player page reports to the play, while its session lasts, and only for a launch of the report's
    /// work that is a play and was made by the report's subject (or anonymously). Anything else changes nothing.
    /// </summary>
    Task ReportAsync(ReportPlayCommand report, CancellationToken ct = default);
}

/// <summary>A work the player played, and when they last started it.</summary>
public sealed record RecentPlay(Guid WorkId, DateTimeOffset LastPlayedAt);

/// <summary>
/// <c>GET /api/me/recent-works</c>: the works the signed-in player started most recently that they may still play,
/// newest first, as catalog cards (logo and cover). Null for an anonymous caller.
/// </summary>
public sealed record ListRecentWorksQuery(string? Subject) : IRequest<IReadOnlyList<RecentWorkView>?>;

/// <summary>A recently played work's card, and when the player last started it.</summary>
public sealed record RecentWorkView(WorkView Work, DateTimeOffset LastPlayedAt);

public sealed class ListRecentWorksQueryHandler(
    IPlayStatsStore stats, WorkReadService access, IWorkMediaRepository media, IWorkLikes likes, TimeProvider clock)
    : IRequestHandler<ListRecentWorksQuery, IReadOnlyList<RecentWorkView>?>
{
    public async Task<IReadOnlyList<RecentWorkView>?> Handle(ListRecentWorksQuery request,
        CancellationToken cancellationToken)
    {
        if (request.Subject is null)
            return null;
        var recent = await stats.RecentAsync(request.Subject, PlayStats.MaxRecent, cancellationToken);
        // The same check as the work's page: a work they may no longer play isn't offered again.
        var reads = await access.ReadPlayableAsync(recent.Select(play => play.WorkId).ToList(), request.Subject,
            PlayStats.MaxRecent,
            ListCatalogQuery.Budget, cancellationToken);
        var playable = reads.Select(read => (Play: recent.First(play => play.WorkId == read.Work!.Access.Id),
            Work: read.Work!,
            IsPublic: WorkMediaAccess.IsPublic(read, clock.GetUtcNow()))).ToList();
        if (playable.Count == 0)
            return [];
        var ids = playable.Select(p => p.Work.Access.Id).ToList();
        var images = await media.ListShownAsync(ids, cancellationToken);
        var counts = await likes.CountAsync(ids, cancellationToken);
        return playable.Select(p => new RecentWorkView(WorkView.Card(p.Work, WorkMediaViews.Work(
            images[p.Work.Access.Id],
            (image, rendition) => WorkMediaViews.PlayerUrl(p.Work.Access.Id, image.Id, rendition, false),
            p.IsPublic, galleryLimit: 1), counts.GetValueOrDefault(p.Work.Access.Id)), p.Play.LastPlayedAt)).ToList();
    }
}
