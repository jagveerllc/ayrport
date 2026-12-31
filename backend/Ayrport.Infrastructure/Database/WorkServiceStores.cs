using System.Text.Json;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.EntityFrameworkCore;
using Ayrport.Application.WorkServices;

namespace Ayrport.Infrastructure.Database;

/// <summary>Advisory transaction locks the work services serialize on, shared with the player data eraser.</summary>
internal static class WorkServiceLocks
{
    public static string Room(Guid roomId) => $"room:{roomId}";

    public static string Rooms(Guid workId, bool test) => $"rooms:{workId}:{test}";

    /// <summary>The writes of one player in one title.</summary>
    public static string Saves(Guid workId, string subject) => $"saves:{workId}:{SecretTokens.Hash(subject)}";

    public static string Settings(Guid workId, string subject) => $"settings:{workId}:{SecretTokens.Hash(subject)}";

    /// <summary>Making a collection or a bookmark: one at a time per person, for their limits.</summary>
    public static string Collections(string owner) => $"collections:{SecretTokens.Hash(owner)}";

    public static string Bookmarks(string owner) => $"bookmarks:{SecretTokens.Hash(owner)}";

    /// <summary>Takes <paramref name="key"/> until the current transaction ends.</summary>
    public static Task TakeAsync(AyrportDbContext db, string key, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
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
        await WorkServiceLocks.TakeAsync(db, WorkServiceLocks.Rooms(creator.WorkId, creator.Test), ct);
        var rooms = db.WorkRooms.Where(x => x.WorkId == creator.WorkId && x.Test == creator.Test &&
            x.ExpiresAt > now);
        if (await rooms.CountAsync(x => x.Creator == creator.Subject, ct) >= WorkRooms.MaxRoomsPerCreator)
            return RoomOutcome.CreatorLimit;
        if (await rooms.CountAsync(ct) >= WorkRooms.MaxLiveRooms)
            return RoomOutcome.WorkLimit;
        db.WorkRooms.Add(new WorkRoomRecord
        {
            Id = roomId, WorkId = creator.WorkId, Test = creator.Test, Creator = creator.Subject,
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
            Hash = hash, WorkId = caller.WorkId, RoomId = roomId, Subject = caller.Subject, Test = caller.Test,
            ExpiresAt = expiresAt
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The room, while it is open, for a player of its work and partition.</summary>
    private IQueryable<WorkRoomRecord> Live(WorkServiceCaller caller, Guid roomId, DateTimeOffset now) =>
        db.WorkRooms.Where(x => x.Id == roomId && x.WorkId == caller.WorkId && x.Test == caller.Test &&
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
