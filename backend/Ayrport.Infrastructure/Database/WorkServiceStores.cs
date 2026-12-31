using System.Text.Json;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Ayrport.Application.WorkServices;
using Ayrport.Application.Common;
using Ayrport.Application.Players;

namespace Ayrport.Infrastructure.Database;

/// <summary>Advisory transaction locks the work services serialize on, shared with the player data eraser.</summary>
internal static class WorkServiceLocks
{
    public static string Room(Guid roomId) => $"room:{roomId}";

    public static string Rooms(Guid workId, bool preview) => $"rooms:{workId}:{preview}";

    /// <summary>Making a board: one at a time per work, for its board limit.</summary>
    public static string Boards(Guid workId) => $"boards:{workId}";

    public static string Preferences(Guid workId, string subject) =>
        $"preferences:{workId}:{SecretTokens.Hash(subject)}";

    /// <summary>Making a collection or a bookmark: one at a time per person, for their limits.</summary>
    public static string Collections(string owner) => $"collections:{SecretTokens.Hash(owner)}";

    public static string Bookmarks(string owner) => $"bookmarks:{SecretTokens.Hash(owner)}";

    /// <summary>Takes <paramref name="key"/> until the current transaction ends.</summary>
    public static Task TakeAsync(AyrportDbContext db, string key, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
}

/// <summary>Players' best scores per board (<see cref="IWorkScoreStore"/>).</summary>
public sealed class WorkScoreStore(AyrportDbContext db, IPlayerNameStore names) : IWorkScoreStore
{
    public async Task<BoardSettings?> FindBoardAsync(Guid workId, string board, CancellationToken ct = default) =>
        (await db.WorkBoards.AsNoTracking().SingleOrDefaultAsync(b => b.WorkId == workId && b.Board == board, ct))
        ?.Settings();

    public async Task<IReadOnlyList<ScoreView>> TopAsync(Guid workId, bool preview, string board,
        BoardSettings settings, int take, string viewer, CancellationToken ct = default)
    {
        var scores = db.WorkScores.AsNoTracking().Where(x => x.WorkId == workId && x.Preview == preview && x.Board == board);
        var top = await (settings.Ascending ? scores.OrderBy(x => x.Score) : scores.OrderByDescending(x => x.Score))
            .ThenBy(x => x.UpdatedAt).ThenBy(x => x.PlayerId)
            .Take(take)
            .Select(x => new { x.Subject, x.PlayerId, x.Score, x.UpdatedAt })
            .ToListAsync(ct);
        var named = await names.FindAsync(top.Select(x => x.Subject).ToArray(), viewer, ct);
        return [.. top.Select(x =>
            new ScoreView(x.PlayerId, x.Score, x.UpdatedAt, named.GetValueOrDefault(x.Subject)?.Handle))];
    }

    public async Task<MyScoreView?> FindAsync(Guid workId, bool preview, string board, BoardSettings settings,
        string subject, CancellationToken ct = default)
    {
        var scores = db.WorkScores.AsNoTracking()
            .Where(x => x.WorkId == workId && x.Preview == preview && x.Board == board);
        var ascending = settings.Ascending;
        return await scores.Where(x => x.Subject == subject)
            .Select(x => new MyScoreView(x.PlayerId, x.Score, x.UpdatedAt,
                scores.Count(o => ascending ? o.Score < x.Score : o.Score > x.Score) + 1))
            .SingleOrDefaultAsync(ct);
    }

    public async Task<(ScoreSubmission Outcome, SubmittedScoreView? Best)> SubmitAsync(WorkServiceCaller caller,
        string board, long score, DateTimeOffset now, CancellationToken ct = default)
    {
        // A board deleted in the studio between finding it and keeping the score: look once more.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var settings = await FindBoardAsync(caller.WorkId, board, ct);
                if (settings is null && !caller.Preview)
                    return (ScoreSubmission.UnknownBoard, null);
                if (settings is null)
                {
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);
                    var made = await WorkBoardStore.MakeAsync(db, caller.WorkId, board, BoardSettings.Default, now,
                        ct);
                    if (made is null)
                        return (ScoreSubmission.BoardLimit, null);
                    var improved = await KeepBestAsync(caller, board, made, score, now, ct);
                    await transaction.CommitAsync(ct);
                    return (ScoreSubmission.Kept, await BestAsync(caller, board, improved, ct));
                }
                var better = await KeepBestAsync(caller, board, settings, score, now, ct);
                return (ScoreSubmission.Kept, await BestAsync(caller, board, better, ct));
            }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.ForeignKeyViolation &&
                attempt == 0)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<SubmittedScoreView> BestAsync(WorkServiceCaller caller, string board, bool improved,
        CancellationToken ct)
    {
        var best = await db.WorkScores.AsNoTracking().SingleAsync(x => x.WorkId == caller.WorkId &&
            x.Preview == caller.Preview && x.Board == board && x.Subject == caller.Subject, ct);
        return new SubmittedScoreView(best.PlayerId, best.Score, best.UpdatedAt, improved);
    }

    /// <summary>
    /// One statement: the player's first score on the board, or a better one by its order. True when it was kept.
    /// </summary>
    private async Task<bool> KeepBestAsync(WorkServiceCaller caller, string board, BoardSettings settings, long score,
        DateTimeOffset now, CancellationToken ct) => settings.Ascending
        ? await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "WorkScores" ("WorkId", "Preview", "Board", "Subject", "PlayerId", "Score", "UpdatedAt")
            VALUES ({caller.WorkId}, {caller.Preview}, {board}, {caller.Subject}, {caller.PlayerId}, {score}, {now})
            ON CONFLICT ("WorkId", "Preview", "Board", "Subject") DO UPDATE
                SET "Score" = excluded."Score", "UpdatedAt" = excluded."UpdatedAt"
                WHERE excluded."Score" < "WorkScores"."Score"
            """, ct) == 1
        : await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "WorkScores" ("WorkId", "Preview", "Board", "Subject", "PlayerId", "Score", "UpdatedAt")
            VALUES ({caller.WorkId}, {caller.Preview}, {board}, {caller.Subject}, {caller.PlayerId}, {score}, {now})
            ON CONFLICT ("WorkId", "Preview", "Board", "Subject") DO UPDATE
                SET "Score" = excluded."Score", "UpdatedAt" = excluded."UpdatedAt"
                WHERE excluded."Score" > "WorkScores"."Score"
            """, ct) == 1;
}

/// <summary>Players' preferences per work (<see cref="IWorkPreferencesStore"/>).</summary>
public sealed class WorkPreferencesStore(AyrportDbContext db) : IWorkPreferencesStore
{
    public async Task<WorkPreferencesView> LoadAsync(Guid workId, string subject, CancellationToken ct = default) =>
        View(await db.WorkPreferences.AsNoTracking()
            .SingleOrDefaultAsync(row => row.WorkId == workId && row.Subject == subject, ct));

    public async Task<WorkPreferencesView> UpdateAsync(Guid workId, string subject,
        Func<JsonElement, JsonElement> merge, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Serializes creation and read/merge/write across API replicas. Distinct keys cannot overwrite each other;
        // concurrent writes to the same key land in commit order.
        await WorkServiceLocks.TakeAsync(db, WorkServiceLocks.Preferences(workId, subject), ct);
        var current = await db.WorkPreferences.SingleOrDefaultAsync(row => row.WorkId == workId &&
            row.Subject == subject, ct);
        var previous = View(current);
        var merged = merge(previous.Data);
        if (WorkPreferences.Same(previous.Data, merged))
        {
            await transaction.CommitAsync(ct);
            return previous;
        }
        if (current is null)
        {
            current = new WorkPreferencesRecord { WorkId = workId, Subject = subject, DataJson = "{}" };
            db.WorkPreferences.Add(current);
        }
        current.DataJson = merged.GetRawText();
        current.Revision++;
        current.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return View(current);
    }

    private static WorkPreferencesView View(WorkPreferencesRecord? row) => new(
        JsonSerializer.Deserialize<JsonElement>(row?.DataJson ?? "{}"), row?.Revision ?? 0, row?.UpdatedAt);
}

/// <summary>
/// Rooms (<see cref="IWorkRoomStore"/>): a row per room with its message sequence, a row per player who joined and
/// didn't leave, and one per retained message. Joining, coming back and sending serialize on the room; reading and
/// presence checks take no lock, and a read writes only when the reader's presence is due for renewal.
/// </summary>
public sealed class WorkRoomStore(AyrportDbContext db) : IWorkRoomStore
{
    public async Task<RoomOutcome> CreateAsync(WorkServiceCaller creator, Guid roomId, DateTimeOffset now,
        CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await WorkServiceLocks.TakeAsync(db, WorkServiceLocks.Rooms(creator.WorkId, creator.Preview), ct);
        var rooms = db.WorkRooms.Where(x => x.WorkId == creator.WorkId && x.Preview == creator.Preview &&
            x.ExpiresAt > now);
        if (await rooms.CountAsync(x => x.Creator == creator.Subject, ct) >= WorkRooms.MaxRoomsPerCreator)
            return RoomOutcome.CreatorLimit;
        if (await rooms.CountAsync(ct) >= WorkRooms.MaxLiveRooms)
            return RoomOutcome.WorkLimit;
        db.WorkRooms.Add(new WorkRoomRecord
        {
            Id = roomId, WorkId = creator.WorkId, Preview = creator.Preview, Creator = creator.Subject,
            ExpiresAt = now + WorkRooms.Lifetime
        });
        db.WorkRoomPlayers.Add(new WorkRoomPlayerRecord { RoomId = roomId, Subject = creator.Subject, SeenAt = now });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return RoomOutcome.Ok;
    }

    public Task<(RoomOutcome Outcome, RoomSnapshot? Room)> JoinAsync(WorkServiceCaller caller, Guid roomId,
        DateTimeOffset now, CancellationToken ct = default) => EnterAsync(caller, roomId, joins: true, 0, now, ct);

    public async Task<(RoomOutcome Outcome, RoomSnapshot? Room)> VisitAsync(WorkServiceCaller caller, Guid roomId,
        long after, DateTimeOffset now, TimeSpan renewAfter, CancellationToken ct = default)
    {
        var since = now - WorkRooms.Presence;
        var due = now - renewAfter;
        // Present and due: renewed in one statement; present and recent: unchanged. Either way, present.
        var renewed = await db.WorkRoomPlayers
            .Where(p => p.RoomId == roomId && p.Subject == caller.Subject && p.SeenAt >= since && p.SeenAt <= due &&
                Live(caller, roomId, now).Any())
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.SeenAt, now), ct);
        if (renewed > 0)
            await Live(caller, roomId, now).Where(r => r.ExpiresAt < now + WorkRooms.LifetimeRenewal)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.ExpiresAt, now + WorkRooms.Lifetime), ct);
        else if (!await IsPresentAsync(caller, roomId, now, ct))
            return await EnterAsync(caller, roomId, joins: false, after, now, ct);
        return await Live(caller, roomId, now).AsNoTracking().SingleOrDefaultAsync(ct) is { } room
            ? (RoomOutcome.Ok, await SnapshotAsync(room, after, now, ct))
            : (RoomOutcome.NotFound, null);
    }

    public async Task<(RoomOutcome Outcome, RoomSnapshot? Room)> SendAsync(WorkServiceCaller caller, Guid roomId,
        string requestId, JsonElement data, DateTimeOffset now, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (outcome, room) = await AdmitAsync(caller, roomId, joins: false, now, ct);
        if (room is null)
            return (outcome, null);
        var playerId = caller.PlayerId;
        var prior = await db.WorkRoomMessages.AsNoTracking().SingleOrDefaultAsync(m => m.RoomId == roomId &&
            m.PlayerId == playerId && m.RequestId == requestId, ct);
        if (prior is not null)
        {
            if (prior.DataJson != data.GetRawText())
                return (RoomOutcome.RequestKeyReused, null);
        }
        else
        {
            room.Sequence++;
            db.WorkRoomMessages.Add(new WorkRoomMessageRecord
            {
                RoomId = roomId, Sequence = room.Sequence, PlayerId = playerId, RequestId = requestId,
                DataJson = data.GetRawText()
            });
            await db.SaveChangesAsync(ct);
            var oldest = room.Sequence - WorkRooms.RetainedMessages;
            await db.WorkRoomMessages.Where(m => m.RoomId == roomId && m.Sequence <= oldest).ExecuteDeleteAsync(ct);
        }
        var snapshot = await SnapshotAsync(room, 0, now, ct);
        await transaction.CommitAsync(ct);
        return (RoomOutcome.Ok, snapshot);
    }

    public async Task<RoomOutcome> LeaveAsync(WorkServiceCaller caller, Guid roomId, DateTimeOffset now,
        CancellationToken ct = default)
    {
        if (!await Live(caller, roomId, now).AnyAsync(ct))
            return RoomOutcome.NotFound;
        return await db.WorkRoomPlayers.Where(p => p.RoomId == roomId && p.Subject == caller.Subject)
            .ExecuteDeleteAsync(ct) > 0 ? RoomOutcome.Ok : RoomOutcome.NotJoined;
    }

    public async Task<bool> IsPresentAsync(WorkServiceCaller caller, Guid roomId, DateTimeOffset now,
        CancellationToken ct = default)
    {
        var since = now - WorkRooms.Presence;
        return await db.WorkRoomPlayers.AnyAsync(p => p.RoomId == roomId && p.Subject == caller.Subject &&
            p.SeenAt >= since && Live(caller, roomId, now).Any(), ct);
    }

    public async Task AddTicketAsync(string hash, WorkServiceCaller caller, Guid roomId, DateTimeOffset expiresAt,
        CancellationToken ct = default)
    {
        db.WorkSocketTickets.Add(new WorkSocketTicketRecord
        {
            Hash = hash, WorkId = caller.WorkId, RoomId = roomId, Subject = caller.Subject, Preview = caller.Preview,
            ExpiresAt = expiresAt
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The room, while it is open, for a player of its work and partition.</summary>
    private IQueryable<WorkRoomRecord> Live(WorkServiceCaller caller, Guid roomId, DateTimeOffset now) =>
        db.WorkRooms.Where(x => x.Id == roomId && x.WorkId == caller.WorkId && x.Preview == caller.Preview &&
            x.ExpiresAt > now);

    /// <summary><see cref="AdmitAsync"/>, then the room's messages after <paramref name="after"/>.</summary>
    private async Task<(RoomOutcome Outcome, RoomSnapshot? Room)> EnterAsync(WorkServiceCaller caller, Guid roomId,
        bool joins, long after, DateTimeOffset now, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (outcome, room) = await AdmitAsync(caller, roomId, joins, now, ct);
        if (room is null)
            return (outcome, null);
        var snapshot = await SnapshotAsync(room, after, now, ct);
        await transaction.CommitAsync(ct);
        return (RoomOutcome.Ok, snapshot);
    }

    /// <summary>
    /// Takes the room's lock and makes the player present in it: someone who isn't needs space, and someone who
    /// never joined, or left, also has to join (<paramref name="joins"/>). No room when they can't be.
    /// </summary>
    private async Task<(RoomOutcome Outcome, WorkRoomRecord? Room)> AdmitAsync(WorkServiceCaller caller, Guid roomId,
        bool joins, DateTimeOffset now, CancellationToken ct)
    {
        await WorkServiceLocks.TakeAsync(db, WorkServiceLocks.Room(roomId), ct);
        if (await Live(caller, roomId, now).SingleOrDefaultAsync(ct) is not { } room)
            return (RoomOutcome.NotFound, null);
        var since = now - WorkRooms.Presence;
        var player = await db.WorkRoomPlayers.SingleOrDefaultAsync(p => p.RoomId == roomId &&
            p.Subject == caller.Subject, ct);
        if (player is null && !joins)
            return (RoomOutcome.NotJoined, null);
        if ((player is null || player.SeenAt < since) &&
            await db.WorkRoomPlayers.CountAsync(p => p.RoomId == roomId && p.SeenAt >= since, ct) >=
            WorkRooms.MaxPlayers)
            return (RoomOutcome.Full, null);
        if (player is null)
            db.WorkRoomPlayers.Add(new WorkRoomPlayerRecord { RoomId = roomId, Subject = caller.Subject, SeenAt = now });
        else
            player.SeenAt = now;
        if (room.ExpiresAt < now + WorkRooms.LifetimeRenewal)
            room.ExpiresAt = now + WorkRooms.Lifetime;
        await db.SaveChangesAsync(ct);
        return (RoomOutcome.Ok, room);
    }

    /// <summary>
    /// The room as of <paramref name="room"/>'s sequence: its present players, least recently active first, and its
    /// retained messages after <paramref name="after"/> (none newer than that sequence, should one land meanwhile).
    /// </summary>
    private async Task<RoomSnapshot> SnapshotAsync(WorkRoomRecord room, long after, DateTimeOffset now,
        CancellationToken ct)
    {
        var since = now - WorkRooms.Presence;
        var subjects = await db.WorkRoomPlayers.AsNoTracking()
            .Where(p => p.RoomId == room.Id && p.SeenAt >= since)
            .OrderBy(p => p.SeenAt).ThenBy(p => p.Subject)
            .Select(p => p.Subject)
            .ToListAsync(ct);
        var retained = db.WorkRoomMessages.AsNoTracking().Where(m => m.RoomId == room.Id &&
            m.Sequence <= room.Sequence);
        var first = await retained.MinAsync(m => (long?)m.Sequence, ct);
        var messages = after >= room.Sequence
            ? []
            : await retained.Where(m => m.Sequence > after).OrderBy(m => m.Sequence).ToListAsync(ct);
        return new RoomSnapshot(room.Id, room.WorkId, room.ExpiresAt, room.Sequence, first, subjects,
            messages.Select(m => new RoomMessage(m.Sequence, m.PlayerId, m.RequestId,
                JsonSerializer.Deserialize<JsonElement>(m.DataJson))).ToList());
    }
}
