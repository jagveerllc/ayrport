using Ayrport.Application.Players;
using Ayrport.Application.Publishing;
using Ayrport.Application.WorkServices;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Players' best scores per board (<see cref="IWorkScoreStore"/>, <see cref="IWorkBoardStore"/>).</summary>
public sealed class WorkScoreStore(AyrportDbContext db, IWorkNameStore names) : IWorkScoreStore, IWorkBoardStore
{
    private IQueryable<WorkScoreRecord> Scores(Guid workId, bool test, string board) =>
        db.WorkScores.AsNoTracking().Where(s => s.WorkId == workId && s.Test == test && s.Board == board);

    private static IQueryable<WorkScoreRecord> Best(IQueryable<WorkScoreRecord> scores, WorkBoard board) =>
        (board.LowestFirst ? scores.OrderBy(s => s.Score) : scores.OrderByDescending(s => s.Score))
        .ThenBy(s => s.UpdatedAt).ThenBy(s => s.PlayerId);

    public async Task<IReadOnlyList<TopScore>> TopAsync(WorkServiceCaller caller, WorkBoard board, CancellationToken ct = default)
    {
        var top = await Best(Scores(caller.WorkId, caller.Test, board.Id), board).Take(WorkScores.TopSize)
            .Select(s => new { s.Subject, s.Score }).ToListAsync(ct);
        var ranks = WorkScores.Ranks([.. top.Select(s => s.Score)]);
        var named = await names.FindAsync(caller.WorkId, [.. top.Select(s => s.Subject)], caller.Subject, ct);
        return [.. top.Select((s, i) => new TopScore(named.GetValueOrDefault(s.Subject)?.Handle, s.Score, ranks[i],
            s.Subject == caller.Subject))];
    }

    public async Task<MyScore> FindAsync(WorkServiceCaller caller, WorkBoard board, CancellationToken ct = default) =>
        await MineAsync(caller.WorkId, caller.Test, board, caller.Subject, ct);

    private async Task<MyScore> MineAsync(Guid workId, bool test, WorkBoard board, string subject, CancellationToken ct)
    {
        var (scores, lowest) = (Scores(workId, test, board.Id), board.LowestFirst);
        return await scores.Where(s => s.Subject == subject).Select(s => new MyScore(s.Score,
            scores.Count(other => lowest ? other.Score < s.Score : other.Score > s.Score) + 1)).SingleOrDefaultAsync(ct) ?? new(null, null);
    }

    public async Task<SubmittedScore> SubmitAsync(WorkServiceCaller caller, WorkBoard board, long score, DateTimeOffset now,
        CancellationToken ct = default)
    {
        // One statement, so that of two scores at the same moment the better one stays.
        var improved = board.LowestFirst
            ? await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "WorkScores" ("WorkId", "Test", "Board", "Subject", "PlayerId", "Score", "UpdatedAt")
                VALUES ({caller.WorkId}, {caller.Test}, {board.Id}, {caller.Subject}, {caller.PlayerId}, {score}, {now})
                ON CONFLICT ("WorkId", "Test", "Board", "Subject") DO UPDATE
                    SET "Score" = excluded."Score", "UpdatedAt" = excluded."UpdatedAt"
                    WHERE excluded."Score" < "WorkScores"."Score"
                """, ct)
            : await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "WorkScores" ("WorkId", "Test", "Board", "Subject", "PlayerId", "Score", "UpdatedAt")
                VALUES ({caller.WorkId}, {caller.Test}, {board.Id}, {caller.Subject}, {caller.PlayerId}, {score}, {now})
                ON CONFLICT ("WorkId", "Test", "Board", "Subject") DO UPDATE
                    SET "Score" = excluded."Score", "UpdatedAt" = excluded."UpdatedAt"
                    WHERE excluded."Score" > "WorkScores"."Score"
                """, ct);
        return improved == 1 ? new(score, true) : new(await Scores(caller.WorkId, caller.Test, board.Id)
            .Where(s => s.Subject == caller.Subject).Select(s => s.Score).SingleAsync(ct), false);
    }

    public async Task<IReadOnlyDictionary<string, WorkBoardFacts>> ListAsync(Guid workId, IReadOnlyList<WorkBoard> boards,
        string? subject, CancellationToken ct = default)
    {
        var facts = new Dictionary<string, WorkBoardFacts>(StringComparer.Ordinal);
        var players = await CountAsync(workId, ct);
        var tops = new Dictionary<string, List<(string Subject, long Score)>>(StringComparer.Ordinal);
        // A title has at most 32 boards, and few have more than one.
        foreach (var board in boards.Where(board => players.GetValueOrDefault(board.Id)?.Players > 0))
            tops[board.Id] = [.. (await Best(Scores(workId, test: false, board.Id), board).Take(WorkBoards.TopSize)
                .Select(s => new { s.Subject, s.Score }).ToListAsync(ct)).Select(s => (s.Subject, s.Score))];
        var named = await names.FindAsync(workId, [.. tops.Values.SelectMany(top => top.Select(s => s.Subject))], subject, ct);
        foreach (var board in boards)
        {
            // The last score can go between the two questions.
            if (tops.GetValueOrDefault(board.Id) is not { Count: > 0 } top) continue;
            var ranks = WorkScores.Ranks([.. top.Select(s => s.Score)]);
            var mine = subject is null ? new MyScore(null, null) : await MineAsync(workId, test: false, board, subject, ct);
            facts[board.Id] = new(players[board.Id].Players, top[0].Score, mine.Best, mine.Rank, [.. top.Select((s, i) =>
                new WorkBoardEntry(ranks[i], named.GetValueOrDefault(s.Subject), s.Score, subject is not null && s.Subject == subject))]);
        }
        return facts;
    }

    public async Task<IReadOnlyDictionary<string, WorkBoardPlayers>> CountAsync(Guid workId, CancellationToken ct = default) =>
        await db.WorkScores.Where(s => s.WorkId == workId).GroupBy(s => s.Board)
            .Select(g => new { Board = g.Key, Players = g.Count(s => !s.Test), Tests = g.Count(s => s.Test) })
            .ToDictionaryAsync(g => g.Board, g => new WorkBoardPlayers(g.Players, g.Tests), StringComparer.Ordinal, ct);

    public Task ClearAsync(Guid workId, string board, CancellationToken ct = default) =>
        db.WorkScores.Where(s => s.WorkId == workId && s.Board == board).ExecuteDeleteAsync(ct);
}
