using System.Text.RegularExpressions;
using MediatR;

namespace Ayrport.Application.GameServices;

/// <summary>A player's best score on a board, by their pseudonym in the game, with their player name if they chose one.</summary>
public sealed record ScoreView(string PlayerId, long Score, DateTimeOffset UpdatedAt, string? Name = null);

/// <summary>A leaderboard entry: a best score and its rank (equal scores share one), and the player's name.</summary>
public sealed record RankedScoreView(string PlayerId, long Score, DateTimeOffset UpdatedAt, int Rank, string? Name);

/// <summary><c>submitScore</c>: the player's best after the submission, and whether this score became it.</summary>
public sealed record SubmittedScoreView(string PlayerId, long Score, DateTimeOffset UpdatedAt, bool Improved);

/// <summary><c>myScore</c> for a player with no score on the board.</summary>
public sealed record NoScoreView(long? Score);

/// <summary>
/// <c>leaderboard</c>: the board's best scores, best first by its order, with how the board reads (title, format).
/// Scores are what games reported, unverified.
/// </summary>
public sealed record LeaderboardView(IReadOnlyList<RankedScoreView> Entries, string Order, bool Verified,
    string Board, string Title, string Format, int Decimals);

public static partial class GameScores
{
    /// <summary>Boards per game (made in the studio, or by the first score in a preview).</summary>
    public const int MaxBoards = 32;

    public const long MaxAbsoluteScore = 1_000_000_000_000;

    /// <summary>Entries in a <c>leaderboard</c> answer.</summary>
    public const int LeaderboardSize = 50;

    public static bool IsBoardKey(string board) => BoardKey().IsMatch(board);

    /// <summary>Ranks sorted scores: 1 + the scores before each that are strictly better (ties share a rank).</summary>
    public static IReadOnlyList<RankedScoreView> Rank(IReadOnlyList<ScoreView> sorted)
    {
        var ranked = new List<RankedScoreView>(sorted.Count);
        for (var i = 0; i < sorted.Count; i++)
        {
            var rank = i > 0 && sorted[i].Score == sorted[i - 1].Score ? ranked[i - 1].Rank : i + 1;
            ranked.Add(new RankedScoreView(sorted[i].PlayerId, sorted[i].Score, sorted[i].UpdatedAt, rank,
                sorted[i].Name));
        }
        return ranked;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]+\z")]
    private static partial Regex BoardKey();
}

public enum ScoreSubmission { Kept, UnknownBoard, BoardLimit }

/// <summary>A player's best on a board with their rank: 1 + the players with a better score.</summary>
public sealed record MyScoreView(string PlayerId, long Score, DateTimeOffset UpdatedAt, int Rank);

public interface IGameScoreStore
{
    /// <summary>The board's settings; null for a board the game hasn't made.</summary>
    Task<BoardSettings?> FindBoardAsync(Guid gameId, string board, CancellationToken ct = default);

    /// <summary>
    /// The board's best scores in the partition, with the names that the viewer sees: best first by its order, then
    /// earliest, then by player id.
    /// </summary>
    Task<IReadOnlyList<ScoreView>> TopAsync(Guid gameId, bool preview, string board, BoardSettings settings,
        int take, string viewer, CancellationToken ct = default);

    Task<MyScoreView?> FindAsync(Guid gameId, bool preview, string board, BoardSettings settings, string subject,
        CancellationToken ct = default);

    /// <summary>
    /// Keeps the player's best on the board by its order: their first score, or <paramref name="score"/> when it beats
    /// the stored one (higher on a descending board, lower on an ascending one). A game's boards are on its public
    /// page, so players never make one: only the first score in a preview, which needs the game's editors, makes the board,
    /// with the default settings and room under <see cref="GameScores.MaxBoards"/>. Only that step serializes on the game.
    /// </summary>
    Task<(ScoreSubmission Outcome, SubmittedScoreView? Best)> SubmitAsync(GameServiceCaller caller, string board,
        long score, DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>
/// <c>submitScore</c>: records the player's score; only their best by the board's order is kept. A board the game doesn't
/// have is 404 <c>unknown-board</c>.
/// </summary>
public sealed record SubmitScoreCommand(GameServiceCaller Caller, string Board, long Score)
    : IRequest<SubmittedScoreView>;

public sealed class SubmitScoreCommandHandler(IGameScoreStore scores, TimeProvider clock)
    : IRequestHandler<SubmitScoreCommand, SubmittedScoreView>
{
    public async Task<SubmittedScoreView> Handle(SubmitScoreCommand request, CancellationToken cancellationToken)
    {
        var (outcome, best) = await scores.SubmitAsync(request.Caller, request.Board, request.Score,
            clock.GetUtcNow(), cancellationToken);
        return outcome switch
        {
            ScoreSubmission.UnknownBoard => throw new GameServiceException(404, "unknown-board",
                "The game has no such scoreboard."),
            ScoreSubmission.BoardLimit => throw new GameServiceException(409, "board-limit",
                $"This game has reached its {GameScores.MaxBoards}-board limit."),
            _ => best!
        };
    }
}

/// <summary><c>leaderboard</c>: the board's top <see cref="GameScores.LeaderboardSize"/> in the caller's partition.</summary>
public sealed record GetLeaderboardQuery(GameServiceCaller Caller, string Board) : IRequest<LeaderboardView>;

public sealed class GetLeaderboardQueryHandler(IGameScoreStore scores)
    : IRequestHandler<GetLeaderboardQuery, LeaderboardView>
{
    public async Task<LeaderboardView> Handle(GetLeaderboardQuery request, CancellationToken cancellationToken)
    {
        var settings = await scores.FindBoardAsync(request.Caller.GameId, request.Board, cancellationToken) ??
            BoardSettings.Default;
        var top = await scores.TopAsync(request.Caller.GameId, request.Caller.Preview, request.Board, settings,
            GameScores.LeaderboardSize, request.Caller.Subject, cancellationToken);
        return new LeaderboardView(GameScores.Rank(top), settings.Order, false, request.Board,
            BoardTitles.For(request.Board, settings.Title), settings.Format, settings.Decimals);
    }
}

/// <summary><c>myScore</c>: the player's own best on the board, and their rank.</summary>
public sealed record GetMyScoreQuery(GameServiceCaller Caller, string Board) : IRequest<object>;

public sealed class GetMyScoreQueryHandler(IGameScoreStore scores) : IRequestHandler<GetMyScoreQuery, object>
{
    public async Task<object> Handle(GetMyScoreQuery request, CancellationToken cancellationToken)
    {
        var settings = await scores.FindBoardAsync(request.Caller.GameId, request.Board, cancellationToken);
        if (settings is null)
            return new NoScoreView(null);
        return (object?)await scores.FindAsync(request.Caller.GameId, request.Caller.Preview, request.Board,
            settings, request.Caller.Subject, cancellationToken) ?? new NoScoreView(null);
    }
}
