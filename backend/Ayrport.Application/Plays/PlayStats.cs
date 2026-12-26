using FluentValidation;
using MediatR;
using Ayrport.Application.Publishing;
using Ayrport.Application.Access;

namespace Ayrport.Application.Plays;

public static class PlayStats
{
    /// <summary>
    /// How long a single play, and a player's hashed subject in a game's day, are kept: as long as the studio's longest
    /// window needs them. Then only the day's counts remain.
    /// </summary>
    public const int PlayerDays = 31;

    /// <summary>How long a game stays in a player's "Recently played" after their last play.</summary>
    public const int RecentDays = 180;

    public const int MaxRecent = 12;

    /// <summary>How many sources, builds and errors the studio shows.</summary>
    public const int MaxRows = 10;
}

/// <summary>One UTC day of a game's plays.</summary>
public sealed record PlayDay(DateOnly Day, int Plays, int SignedInPlays, int Players);

/// <summary>
/// The load times of a window: how many plays reported one, the median and the time the slowest tenth took longer than,
/// in milliseconds.
/// </summary>
public sealed record LoadTimeView(int Plays, int MedianMilliseconds, int SlowestTenthMilliseconds);

/// <summary>How long the plays of a window lasted: how many reported it, the median and all of them together.</summary>
public sealed record PlayTimeView(int Plays, int MedianSeconds, long TotalSeconds);

/// <summary>The plays that share something. Its name is null where the player page didn't say.</summary>
public sealed record PlayShare(string? Name, int Plays);

/// <summary>How one build did in the window. A deleted build has no version and no date.</summary>
public sealed record ReleasePlays(Guid ReleaseId, string? Version, DateTimeOffset? CreatedAt, int Plays,
    int? MedianSeconds, int? MedianLoadMilliseconds, int PlaysWithErrors);

/// <summary>A place where a build's scripts failed, and in how many plays.</summary>
public sealed record ErrorPlays(Guid ReleaseId, string Type, string File, int Line, int Column, int Plays,
    DateOnly LastDay);

/// <summary>
/// What the store has for a game over a window of days. <see cref="Days"/> has only days with plays, and a player
/// returned when they played on more than one day of the window.
/// </summary>
public sealed record GamePlayFacts(IReadOnlyList<PlayDay> Days, int Players, int ReturningPlayers, long AllTimePlays,
    LoadTimeView? LoadTime, PlayTimeView? PlayTime, IReadOnlyList<PlayShare> Sources, IReadOnlyList<PlayShare> Devices,
    IReadOnlyList<ReleasePlays> Releases, IReadOnlyList<ErrorPlays> Errors);

public interface IPlayStatsStore
{
    /// <summary>The game's plays from <paramref name="from"/> to <paramref name="to"/>.</summary>
    Task<GamePlayFacts> GetAsync(Guid gameId, DateOnly from, DateOnly to, CancellationToken ct = default);

    /// <summary>The games the player started most recently, newest first. Stories and other works aren't games.</summary>
    Task<IReadOnlyList<RecentPlay>> RecentAsync(string subject, int take, CancellationToken ct = default);
}

/// <summary>
/// A game's plays for its studio: one entry per day of the window, oldest first, zeros included, and what the player
/// page reported about them. The lists have the most played first, the builds the newest.
/// </summary>
public sealed record GamePlayStatsView(int Days, IReadOnlyList<PlayDay> Daily, int Plays, int SignedInPlays,
    int Players, int ReturningPlayers, long AllTimePlays, LoadTimeView? LoadTime, PlayTimeView? PlayTime,
    IReadOnlyList<PlayShare> Sources, IReadOnlyList<PlayShare> Devices, IReadOnlyList<ReleasePlays> Releases,
    IReadOnlyList<ErrorPlays> Errors);

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/games/{gameId}/stats[?days=n]</c>: the game's plays over the last
/// <paramref name="Days"/> UTC days (today included), for its editors (any role but Viewer). Anyone else, and a game
/// of another workspace, gets <see cref="StudioOutcome.NotFound"/>.
/// </summary>
public sealed record GetGamePlayStatsQuery(string? Subject, string WorkspaceId, Guid GameId, int Days = 30)
    : IRequest<StudioResult<GamePlayStatsView>>;

public sealed class GetGamePlayStatsQueryValidator : AbstractValidator<GetGamePlayStatsQuery>
{
    public GetGamePlayStatsQueryValidator() =>
        RuleFor(x => x.Days).InclusiveBetween(1, PlayStats.PlayerDays - 1)
            .WithMessage("Days must be between 1 and 30.");
}

public sealed class GetGamePlayStatsQueryHandler(
    IStudioGameStore games, IWorkspaceMemberships memberships, IPlayStatsStore stats, TimeProvider clock)
    : IRequestHandler<GetGamePlayStatsQuery, StudioResult<GamePlayStatsView>>
{
    public async Task<StudioResult<GamePlayStatsView>> Handle(GetGamePlayStatsQuery request,
        CancellationToken cancellationToken)
    {
        var game = await games.FindAsync(request.GameId, edit: false, cancellationToken);
        if (game is null || game.WorkspaceId != request.WorkspaceId ||
            !await StudioAccess.IsEditorAsync(memberships, request.WorkspaceId, request.Subject, cancellationToken))
            return StudioOutcome.NotFound;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var from = today.AddDays(1 - request.Days);
        var facts = await stats.GetAsync(game.Id, from, today, cancellationToken);
        var byDay = facts.Days.ToDictionary(d => d.Day);
        var daily = Enumerable.Range(0, request.Days).Select(i => from.AddDays(i))
            .Select(day => byDay.GetValueOrDefault(day) ?? new PlayDay(day, 0, 0, 0)).ToList();
        return StudioResult<GamePlayStatsView>.Ok(new GamePlayStatsView(request.Days, daily,
            daily.Sum(d => d.Plays), daily.Sum(d => d.SignedInPlays), facts.Players, facts.ReturningPlayers,
            facts.AllTimePlays, facts.LoadTime, facts.PlayTime, facts.Sources, facts.Devices, facts.Releases,
            facts.Errors));
    }
}
