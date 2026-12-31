using Ayrport.Application.WorkServices;
using Ayrport.Application.Players;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

public static class WorkBoardRecords
{
    public static BoardSettings Settings(this WorkBoardRecord row) =>
        new(row.Title, row.Order, row.Format, row.Decimals);

    public static WorkBoardRow Row(this WorkBoardRecord row) => new(row.Board, row.Settings(), row.CreatedAt);
}

/// <summary>Boards and their settings (<see cref="IWorkBoardStore"/>).</summary>
public sealed class WorkBoardStore(AyrportDbContext db, IPlayerNameStore names) : IWorkBoardStore
{
    public async Task<IReadOnlyList<WorkBoardFacts>> ListAsync(Guid workId, string? subject,
        CancellationToken ct = default)
    {
        var published = db.WorkScores.AsNoTracking().Where(s => s.WorkId == workId && !s.Preview);
        var boards = await db.WorkBoards.AsNoTracking().Where(b => b.WorkId == workId).OrderBy(b => b.Board)
            .ToListAsync(ct);
        // A work has at most 32 boards, so this is a handful of rows.
        var totals = (await published.GroupBy(s => s.Board)
                .Select(g => new { Board = g.Key, Players = g.Count(), High = g.Max(s => s.Score), Low = g.Min(s => s.Score) })
                .ToListAsync(ct))
            .ToDictionary(t => t.Board, StringComparer.Ordinal);
        var mine = subject is null
            ? new Dictionary<string, (long Score, int Rank)>()
            : (await (from s in published
                        join b in db.WorkBoards on new { s.WorkId, s.Board } equals new { b.WorkId, b.Board }
                        where s.Subject == subject
                        select new
                        {
                            s.Board, s.Score,
                            Above = published.Count(o => o.Board == s.Board &&
                                (b.Order == BoardOrders.Ascending ? o.Score < s.Score : o.Score > s.Score))
                        })
                    .ToListAsync(ct))
                .ToDictionary(s => s.Board, s => (Score: s.Score, Rank: s.Above + 1), StringComparer.Ordinal);
        var leaders = await TopAsync(workId, ct);
        var named = await names.FindAsync(leaders.Select(t => t.Subject).ToArray(), subject, ct);
        var tops = leaders.ToLookup(t => t.Board, StringComparer.Ordinal);
        return boards.Where(b => totals.ContainsKey(b.Board))
            .Select(b =>
            {
                var total = totals[b.Board];
                var best = b.Order == BoardOrders.Ascending ? total.Low : total.High;
                var top = Ranked(b.Settings(), tops[b.Board], named, subject);
                return mine.TryGetValue(b.Board, out var own)
                    ? new WorkBoardFacts(b.Row(), total.Players, best, own.Score, own.Rank, top)
                    : new WorkBoardFacts(b.Row(), total.Players, best, null, null, top);
            })
            .ToList();
    }

    /// <summary>A top row: the score's board and the player.</summary>
    private sealed record TopRow(string Board, string Subject, string PlayerId, long Score, DateTimeOffset UpdatedAt);

    /// <summary>
    /// Every published board's top <see cref="WorkBoards.TopSize"/> in one statement: per board, the best by its order
    /// (each branch can read the scores index in its order), then earliest, then by player id.
    /// </summary>
    private Task<List<TopRow>> TopAsync(Guid workId, CancellationToken ct) => db.Database.SqlQuery<TopRow>($"""
        SELECT b."Board", t."Subject", t."PlayerId", t."Score", t."UpdatedAt"
        FROM "WorkBoards" AS b
        CROSS JOIN LATERAL (
            (SELECT s."Subject", s."PlayerId", s."Score", s."UpdatedAt" FROM "WorkScores" AS s
             WHERE b."Order" = 'ascending' AND s."WorkId" = b."WorkId" AND NOT s."Preview" AND s."Board" = b."Board"
             ORDER BY s."Score", s."UpdatedAt", s."PlayerId" LIMIT {WorkBoards.TopSize})
            UNION ALL
            (SELECT s."Subject", s."PlayerId", s."Score", s."UpdatedAt" FROM "WorkScores" AS s
             WHERE b."Order" <> 'ascending' AND s."WorkId" = b."WorkId" AND NOT s."Preview" AND s."Board" = b."Board"
             ORDER BY s."Score" DESC, s."UpdatedAt", s."PlayerId" LIMIT {WorkBoards.TopSize})
        ) AS t
        WHERE b."WorkId" = {workId}
        """).ToListAsync(ct);

    /// <summary>A board's top rows in its order, ranked: from the first, so equal scores share the rank they'd have.</summary>
    private static IReadOnlyList<WorkBoardEntry> Ranked(BoardSettings settings, IEnumerable<TopRow> rows,
        IReadOnlyDictionary<string, ProfileSummary> named, string? subject)
    {
        var sorted = (settings.Ascending ? rows.OrderBy(r => r.Score) : rows.OrderByDescending(r => r.Score))
            .ThenBy(r => r.UpdatedAt).ThenBy(r => r.PlayerId, StringComparer.Ordinal).ToList();
        var entries = new List<WorkBoardEntry>(sorted.Count);
        for (var i = 0; i < sorted.Count; i++)
        {
            var rank = i > 0 && sorted[i].Score == sorted[i - 1].Score ? entries[i - 1].Rank : i + 1;
            entries.Add(new WorkBoardEntry(rank, named.GetValueOrDefault(sorted[i].Subject), sorted[i].Score,
                subject is not null && sorted[i].Subject == subject));
        }
        return entries;
    }

    public async Task<IReadOnlyList<StudioBoardFacts>> ListStudioAsync(Guid workId, CancellationToken ct = default)
    {
        var boards = await db.WorkBoards.AsNoTracking().Where(b => b.WorkId == workId).OrderBy(b => b.Board)
            .ToListAsync(ct);
        var counts = await db.WorkScores.AsNoTracking().Where(s => s.WorkId == workId)
            .GroupBy(s => new { s.Board, s.Preview })
            .Select(g => new { g.Key.Board, g.Key.Preview, Players = g.Count() })
            .ToListAsync(ct);
        int Count(string board, bool preview) =>
            counts.FirstOrDefault(c => c.Board == board && c.Preview == preview)?.Players ?? 0;
        return boards.Select(b => new StudioBoardFacts(b.Row(), Count(b.Board, false), Count(b.Board, true)))
            .ToList();
    }

    public async Task<BoardSave> SaveAsync(Guid workId, string board, BoardSettings settings, DateTimeOffset now,
        bool draftOnly = false, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var work = await LockWorkAsync(workId, ct);
        if (work is null || work.HiddenAt != null) return BoardSave.Unavailable;
        // Publication must be checked under the same lock as board creation and edits.
        if (draftOnly && work.IsPublished) return BoardSave.PublishedWorkEditForbidden;
        if (await MakeAsync(db, workId, board, settings with { Title = null }, now, ct) is null)
            return BoardSave.BoardLimit;
        var row = await db.WorkBoards.SingleAsync(b => b.WorkId == workId && b.Board == board, ct);
        row.Order = settings.Order;
        row.Format = settings.Format;
        row.Decimals = settings.Decimals;
        row.UpdatedAt = now;
        if (row.Title != settings.Title)
        {
            row.Title = settings.Title;
            await WorkLiveDetails.RefreshListingAsync(db, work, now, ct);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return BoardSave.Saved;
    }

    private Task<WorkRecord?> LockWorkAsync(Guid workId, CancellationToken ct) => db.Works
        .FromSqlInterpolated($"SELECT *, xmin FROM \"Works\" WHERE \"Id\" = {workId} FOR UPDATE")
        .SingleOrDefaultAsync(g => g.RetiredAt == null, ct);

    public async Task<bool> DeleteAsync(Guid workId, string board, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var work = await LockWorkAsync(workId, ct);
        if (work is null || work.HiddenAt != null) return false;
        await WorkServiceLocks.TakeAsync(db, WorkServiceLocks.Boards(workId), ct);
        var row = await db.WorkBoards.SingleOrDefaultAsync(b => b.WorkId == workId && b.Board == board, ct);
        if (row is null) return false;
        db.WorkBoards.Remove(row);
        if (row.Title is not null)
            await WorkLiveDetails.RefreshListingAsync(db, work, now, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// Makes the board with <paramref name="settings"/> unless it exists, within the current transaction: under the
    /// work's board lock, so the 32-board limit holds. The board's settings (its own when it existed); null when it is
    /// new and the work has 32.
    /// </summary>
    internal static async Task<BoardSettings?> MakeAsync(AyrportDbContext db, Guid workId, string board,
        BoardSettings settings, DateTimeOffset now, CancellationToken ct)
    {
        await WorkServiceLocks.TakeAsync(db, WorkServiceLocks.Boards(workId), ct);
        var boards = db.WorkBoards.AsNoTracking().Where(b => b.WorkId == workId);
        var existing = await boards.SingleOrDefaultAsync(b => b.Board == board, ct);
        if (existing is not null)
            return existing.Settings();
        if (await boards.CountAsync(ct) >= WorkScores.MaxBoards)
            return null;
        var made = db.WorkBoards.Add(new WorkBoardRecord
        {
            WorkId = workId, Board = board, Title = settings.Title, Order = settings.Order, Format = settings.Format,
            Decimals = settings.Decimals, CreatedAt = now, UpdatedAt = now
        });
        await db.SaveChangesAsync(ct);
        // Boards are changed and deleted with set-based statements, which a tracked copy would outlive.
        made.State = EntityState.Detached;
        return settings;
    }
}
