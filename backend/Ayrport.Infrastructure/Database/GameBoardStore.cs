using Ayrport.Application.GameServices;
using Ayrport.Application.Players;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public static class GameBoardRecords
{
    public static BoardSettings Settings(this GameBoardRecord row) =>
        new(row.Title, row.Order, row.Format, row.Decimals);

    public static GameBoardRow Row(this GameBoardRecord row) => new(row.Board, row.Settings(), row.CreatedAt);
}

/// <summary>Boards and their settings (<see cref="IGameBoardStore"/>).</summary>
public sealed class GameBoardStore(AyrportDbContext db, IPlayerNameStore names) : IGameBoardStore
{
    public async Task<IReadOnlyList<GameBoardFacts>> ListAsync(Guid gameId, string? subject,
        CancellationToken ct = default)
    {
        var published = db.GameScores.AsNoTracking().Where(s => s.GameId == gameId && !s.Preview);
        var boards = await db.GameBoards.AsNoTracking().Where(b => b.GameId == gameId).OrderBy(b => b.Board)
            .ToListAsync(ct);
        // A game has at most 32 boards, so this is a handful of rows.
        var totals = (await published.GroupBy(s => s.Board)
                .Select(g => new { Board = g.Key, Players = g.Count(), High = g.Max(s => s.Score), Low = g.Min(s => s.Score) })
                .ToListAsync(ct))
            .ToDictionary(t => t.Board, StringComparer.Ordinal);
        var mine = subject is null
            ? new Dictionary<string, (long Score, int Rank)>()
            : (await (from s in published
                        join b in db.GameBoards on new { s.GameId, s.Board } equals new { b.GameId, b.Board }
                        where s.Subject == subject
                        select new
                        {
                            s.Board, s.Score,
                            Above = published.Count(o => o.Board == s.Board &&
                                (b.Order == BoardOrders.Ascending ? o.Score < s.Score : o.Score > s.Score))
                        })
                    .ToListAsync(ct))
                .ToDictionary(s => s.Board, s => (Score: s.Score, Rank: s.Above + 1), StringComparer.Ordinal);
        var leaders = await TopAsync(gameId, ct);
        var named = await names.FindAsync(leaders.Select(t => t.Subject).ToArray(), subject, ct);
        var tops = leaders.ToLookup(t => t.Board, StringComparer.Ordinal);
        return boards.Where(b => totals.ContainsKey(b.Board))
            .Select(b =>
            {
                var total = totals[b.Board];
                var best = b.Order == BoardOrders.Ascending ? total.Low : total.High;
                var top = Ranked(b.Settings(), tops[b.Board], named, subject);
                return mine.TryGetValue(b.Board, out var own)
                    ? new GameBoardFacts(b.Row(), total.Players, best, own.Score, own.Rank, top)
                    : new GameBoardFacts(b.Row(), total.Players, best, null, null, top);
            })
            .ToList();
    }

    /// <summary>A top row: the score's board and the player.</summary>
    private sealed record TopRow(string Board, string Subject, string PlayerId, long Score, DateTimeOffset UpdatedAt);

    /// <summary>
    /// Every published board's top <see cref="GameBoards.TopSize"/> in one statement: per board, the best by its order
    /// (each branch can read the scores index in its order), then earliest, then by player id.
    /// </summary>
    private Task<List<TopRow>> TopAsync(Guid gameId, CancellationToken ct) => db.Database.SqlQuery<TopRow>($"""
        SELECT b."Board", t."Subject", t."PlayerId", t."Score", t."UpdatedAt"
        FROM "GameBoards" AS b
        CROSS JOIN LATERAL (
            (SELECT s."Subject", s."PlayerId", s."Score", s."UpdatedAt" FROM "GameScores" AS s
             WHERE b."Order" = 'ascending' AND s."GameId" = b."GameId" AND NOT s."Preview" AND s."Board" = b."Board"
             ORDER BY s."Score", s."UpdatedAt", s."PlayerId" LIMIT {GameBoards.TopSize})
            UNION ALL
            (SELECT s."Subject", s."PlayerId", s."Score", s."UpdatedAt" FROM "GameScores" AS s
             WHERE b."Order" <> 'ascending' AND s."GameId" = b."GameId" AND NOT s."Preview" AND s."Board" = b."Board"
             ORDER BY s."Score" DESC, s."UpdatedAt", s."PlayerId" LIMIT {GameBoards.TopSize})
        ) AS t
        WHERE b."GameId" = {gameId}
        """).ToListAsync(ct);

    /// <summary>A board's top rows in its order, ranked: from the first, so equal scores share the rank they'd have.</summary>
    private static IReadOnlyList<GameBoardEntry> Ranked(BoardSettings settings, IEnumerable<TopRow> rows,
        IReadOnlyDictionary<string, ProfileSummary> named, string? subject)
    {
        var sorted = (settings.Ascending ? rows.OrderBy(r => r.Score) : rows.OrderByDescending(r => r.Score))
            .ThenBy(r => r.UpdatedAt).ThenBy(r => r.PlayerId, StringComparer.Ordinal).ToList();
        var entries = new List<GameBoardEntry>(sorted.Count);
        for (var i = 0; i < sorted.Count; i++)
        {
            var rank = i > 0 && sorted[i].Score == sorted[i - 1].Score ? entries[i - 1].Rank : i + 1;
            entries.Add(new GameBoardEntry(rank, named.GetValueOrDefault(sorted[i].Subject), sorted[i].Score,
                subject is not null && sorted[i].Subject == subject));
        }
        return entries;
    }

    public async Task<IReadOnlyList<StudioBoardFacts>> ListStudioAsync(Guid gameId, CancellationToken ct = default)
    {
        var boards = await db.GameBoards.AsNoTracking().Where(b => b.GameId == gameId).OrderBy(b => b.Board)
            .ToListAsync(ct);
        var counts = await db.GameScores.AsNoTracking().Where(s => s.GameId == gameId)
            .GroupBy(s => new { s.Board, s.Preview })
            .Select(g => new { g.Key.Board, g.Key.Preview, Players = g.Count() })
            .ToListAsync(ct);
        int Count(string board, bool preview) =>
            counts.FirstOrDefault(c => c.Board == board && c.Preview == preview)?.Players ?? 0;
        return boards.Select(b => new StudioBoardFacts(b.Row(), Count(b.Board, false), Count(b.Board, true)))
            .ToList();
    }

    public async Task<BoardSave> SaveAsync(Guid gameId, string board, BoardSettings settings, DateTimeOffset now,
        bool draftOnly = false, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var game = await LockGameAsync(gameId, ct);
        if (game is null || game.HiddenAt != null) return BoardSave.Unavailable;
        // Publication must be checked under the same lock as board creation and edits.
        if (draftOnly && game.IsPublished) return BoardSave.PublishedGameEditForbidden;
        if (await MakeAsync(db, gameId, board, settings with { Title = null }, now, ct) is null)
            return BoardSave.BoardLimit;
        var row = await db.GameBoards.SingleAsync(b => b.GameId == gameId && b.Board == board, ct);
        row.Order = settings.Order;
        row.Format = settings.Format;
        row.Decimals = settings.Decimals;
        row.UpdatedAt = now;
        if (row.Title != settings.Title)
        {
            row.Title = settings.Title;
            await GameLiveDetails.RefreshListingAsync(db, game, now, ct);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return BoardSave.Saved;
    }

    private Task<GameRecord?> LockGameAsync(Guid gameId, CancellationToken ct) => db.Games
        .FromSqlInterpolated($"SELECT *, xmin FROM \"Games\" WHERE \"Id\" = {gameId} FOR UPDATE")
        .SingleOrDefaultAsync(g => g.RetiredAt == null, ct);

    public async Task<bool> DeleteAsync(Guid gameId, string board, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var game = await LockGameAsync(gameId, ct);
        if (game is null || game.HiddenAt != null) return false;
        await GameServiceLocks.TakeAsync(db, GameServiceLocks.Boards(gameId), ct);
        var row = await db.GameBoards.SingleOrDefaultAsync(b => b.GameId == gameId && b.Board == board, ct);
        if (row is null) return false;
        db.GameBoards.Remove(row);
        if (row.Title is not null)
            await GameLiveDetails.RefreshListingAsync(db, game, now, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Makes the board with <paramref name="settings"/> unless it exists, within the current transaction: under the
    /// game's board lock, so the 32-board limit holds. The board's settings (its own when it existed); null when it is
    /// new and the game has 32.
    /// </summary>
    internal static async Task<BoardSettings?> MakeAsync(AyrportDbContext db, Guid gameId, string board,
        BoardSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        await GameServiceLocks.TakeAsync(db, GameServiceLocks.Boards(gameId), ct);
        var boards = db.GameBoards.AsNoTracking().Where(b => b.GameId == gameId);
        var existing = await boards.SingleOrDefaultAsync(b => b.Board == board, ct);
        if (existing is not null)
            return existing.Settings();
        if (await boards.CountAsync(ct) >= GameScores.MaxBoards)
            return null;
        var made = db.GameBoards.Add(new GameBoardRecord
        {
            GameId = gameId, Board = board, Title = settings.Title, Order = settings.Order, Format = settings.Format,
            Decimals = settings.Decimals, CreatedAt = now, UpdatedAt = now
        });
        await db.SaveChangesAsync(ct);
        // Boards are changed and deleted with set-based statements, which a tracked copy would outlive.
        made.State = EntityState.Detached;
        return settings;
    }
}
