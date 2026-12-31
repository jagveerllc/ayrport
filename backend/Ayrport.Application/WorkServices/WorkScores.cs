using Ayrport.Application.Publishing;
using MediatR;

namespace Ayrport.Application.WorkServices;

/// <summary>The player's best after a submission, and whether this score became it.</summary>
public sealed record SubmittedScore(long Best, bool Improved);

/// <summary>The player's own best and its rank. Both null without a score.</summary>
public sealed record MyScore(long? Best, int? Rank);

/// <param name="Name">What the player wants to show in this title. Null when that is nothing.</param>
/// <param name="Me">It is the player who asks.</param>
public sealed record TopScore(string? Name, long Score, int Rank, bool Me);

public sealed record TopScores(IReadOnlyList<TopScore> Entries);

public static class WorkScores
{
    public const long MaxAbsolute = 1_000_000_000_000;

    /// <summary>The most entries in <c>scores.top</c>.</summary>
    public const int TopSize = 50;

    /// <summary>The rank of each of these sorted scores: one more than all that are better, so equal ones share it (1, 1, 3).</summary>
    public static IReadOnlyList<int> Ranks(IReadOnlyList<long> sorted)
    {
        var ranks = new int[sorted.Count];
        for (var i = 0; i < ranks.Length; i++) ranks[i] = i > 0 && sorted[i] == sorted[i - 1] ? ranks[i - 1] : i + 1;
        return ranks;
    }
}

/// <summary>Best scores: one for each player on each board, and apart for tests. A score is what the work says. Nobody checked it.</summary>
public interface IWorkScoreStore
{
    /// <summary>
    /// The board's <see cref="WorkScores.TopSize"/> best, equal ones in the order they were reached, with the names that the
    /// players agreed to show in this title.
    /// </summary>
    Task<IReadOnlyList<TopScore>> TopAsync(WorkServiceCaller caller, WorkBoard board, CancellationToken ct = default);

    Task<MyScore> FindAsync(WorkServiceCaller caller, WorkBoard board, CancellationToken ct = default);

    /// <summary>Keeps the score when it is the player's first on the board or a better one. A worse one never replaces it.</summary>
    Task<SubmittedScore> SubmitAsync(WorkServiceCaller caller, WorkBoard board, long score, DateTimeOffset now,
        CancellationToken ct = default);
}

public sealed record SubmitScoreCommand(WorkServiceCaller Caller, WorkBoard Board, long Score) : IRequest<SubmittedScore>;
public sealed record GetMyScoreQuery(WorkServiceCaller Caller, WorkBoard Board) : IRequest<MyScore>;
public sealed record GetTopScoresQuery(WorkServiceCaller Caller, WorkBoard Board) : IRequest<TopScores>;

public sealed class WorkScoresHandler(IWorkScoreStore scores, TimeProvider clock) : IRequestHandler<SubmitScoreCommand, SubmittedScore>,
    IRequestHandler<GetMyScoreQuery, MyScore>, IRequestHandler<GetTopScoresQuery, TopScores>
{
    public Task<SubmittedScore> Handle(SubmitScoreCommand request, CancellationToken ct) =>
        scores.SubmitAsync(request.Caller, request.Board, request.Score, clock.GetUtcNow(), ct);

    public Task<MyScore> Handle(GetMyScoreQuery request, CancellationToken ct) => scores.FindAsync(request.Caller, request.Board, ct);

    public async Task<TopScores> Handle(GetTopScoresQuery request, CancellationToken ct) =>
        new(await scores.TopAsync(request.Caller, request.Board, ct));
}
