using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Threading.Channels;
using Ayrport.Application.WorkServices;

namespace Ayrport.Api.WorkServices;

/// <summary>One live socket of a player in a room, and the events that wait to be sent to it.</summary>
internal sealed class LivePeer(Guid work, Guid room, string subject, bool preview, DateTimeOffset checkedUntil)
{
    /// <summary>
    /// Everybody in a full room may send a whole burst at the same moment, and nobody loses their connection to it. The
    /// events are shared by the room's sockets, so a longer queue costs little.
    /// </summary>
    public const int MaxWaiting = WorkRooms.MaxPlayers * WorkRooms.EventBurst;

    private readonly Channel<byte[]> events = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(MaxWaiting)
        { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
    private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public WorkServiceCaller Caller { get; } = new(work, subject, preview);
    public Guid Room { get; } = room;
    public ChannelReader<byte[]> Events => events.Reader;

    /// <summary>Completes when the connection has to close, whatever it is doing.</summary>
    public Task Ended => ended.Task;

    /// <summary>UTC ticks until which the last successful check covers this socket.</summary>
    public long CheckedUntil = checkedUntil.UtcTicks;

    /// <summary>The newest check of this socket's access; only one runs at a time.</summary>
    public Task<bool>? Check;

    /// <summary>UTC ticks before which a heartbeat isn't served again.</summary>
    public long NextHeartbeat;

    public void End(Exception? error = null)
    {
        if (error is null) ended.TrySetResult();
        else ended.TrySetException(error);
    }

    /// <summary>Queues an event. A socket that reads so slowly that its queue is full ends.</summary>
    public void Deliver(byte[] message)
    {
        if (!events.Writer.TryWrite(message)) End();
    }
}

/// <summary>The live sockets of this replica by room, with the most that it holds for everybody and for one person.</summary>
internal sealed class LivePeers
{
    public const int Max = 1000;

    /// <summary>A player's page keeps one socket; the second is a reconnect whose first one hasn't timed out yet.</summary>
    public const int MaxPerWork = 2;

    /// <summary>One person's sockets in all works, so that nobody can take a replica's places alone.</summary>
    public const int MaxPerPerson = 8;

    private readonly ConcurrentDictionary<Guid, ImmutableArray<LivePeer>> rooms = new();
    private readonly object changes = new();

    /// <summary>False when there is no place for it.</summary>
    public bool TryAdd(LivePeer peer)
    {
        lock (changes)
        {
            var (all, own, ownHere) = (0, 0, 0);
            foreach (var other in rooms.Values.SelectMany(room => room))
            {
                all++;
                if (other.Caller.Subject != peer.Caller.Subject) continue;
                own++;
                if (other.Caller.WorkId == peer.Caller.WorkId) ownHere++;
            }
            if (all >= Max || own >= MaxPerPerson || ownHere >= MaxPerWork) return false;
            rooms[peer.Room] = rooms.GetValueOrDefault(peer.Room, []).Add(peer);
            return true;
        }
    }

    public void Remove(LivePeer peer)
    {
        lock (changes)
        {
            if (!rooms.TryGetValue(peer.Room, out var there)) return;
            if (there.Remove(peer) is { IsEmpty: false } left) rooms[peer.Room] = left;
            else rooms.TryRemove(peer.Room, out _);
        }
    }

    /// <summary>Queues an event for everybody in the room.</summary>
    public void Deliver(Guid room, byte[] message)
    {
        if (!rooms.TryGetValue(room, out var there)) return;
        foreach (var peer in there) peer.Deliver(message);
    }

    public void EndAll()
    {
        foreach (var peer in rooms.Values.SelectMany(room => room)) peer.End();
    }
}
