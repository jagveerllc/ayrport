using Ayrport.Api.GameServices;
using Ayrport.Application.GameServices;

namespace Ayrport.Tests.GameServices;

/// <summary>Who gets a live event, how many may wait for a slow connection, and how many connections there may be.</summary>
public sealed class LivePeersTests
{
    private static readonly Guid Game = Guid.NewGuid();

    private static LivePeer Peer(Guid room, string subject, Guid? game = null) =>
        new(game ?? Game, room, subject, preview: false, DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_burst_from_everybody_in_a_full_room_closes_nobody()
    {
        var peers = new LivePeers();
        var (room, other) = (Guid.NewGuid(), Guid.NewGuid());
        var players = Enumerable.Range(0, GameRooms.MaxPlayers).Select(i => Peer(room, $"player-{i}")).ToArray();
        var elsewhere = Peer(other, "elsewhere");
        Assert.All([.. players, elsewhere], peer => Assert.True(peers.TryAdd(peer)));

        // Nobody reads meanwhile, as while the network of all of them stalls.
        for (var i = 0; i < GameRooms.MaxPlayers * GameRooms.EventBurst; i++) peers.Deliver(room, [1]);

        Assert.All(players, player => Assert.False(player.Ended.IsCompleted));
        Assert.False(elsewhere.Events.TryRead(out _));

        // One of them catches up. The others are too slow for what follows and end; it goes on.
        while (players[0].Events.TryRead(out _)) { }
        peers.Deliver(room, [2]);
        Assert.False(players[0].Ended.IsCompleted);
        Assert.True(players[0].Events.TryRead(out var last));
        Assert.Equal([2], last);
        Assert.All(players[1..], player => Assert.True(player.Ended.IsCompletedSuccessfully));
    }

    [Fact]
    public void One_person_holds_a_few_connections_and_a_replica_a_thousand()
    {
        var peers = new LivePeers();
        var first = Peer(Guid.NewGuid(), "one");
        Assert.True(peers.TryAdd(first));
        Assert.True(peers.TryAdd(Peer(Guid.NewGuid(), "one")));
        Assert.False(peers.TryAdd(Peer(Guid.NewGuid(), "one")));
        for (var i = LivePeers.MaxPerGame; i < LivePeers.MaxPerPerson; i++)
            Assert.True(peers.TryAdd(Peer(Guid.NewGuid(), "one", Guid.NewGuid())));
        Assert.False(peers.TryAdd(Peer(Guid.NewGuid(), "one", Guid.NewGuid())));

        // A closed one makes room.
        peers.Remove(first);
        peers.Remove(first);
        Assert.True(peers.TryAdd(Peer(Guid.NewGuid(), "one")));

        for (var i = LivePeers.MaxPerPerson; i < LivePeers.Max; i++)
            Assert.True(peers.TryAdd(Peer(first.Room, $"player-{i}")));
        Assert.False(peers.TryAdd(Peer(first.Room, "late")));
        peers.EndAll();
    }
}
