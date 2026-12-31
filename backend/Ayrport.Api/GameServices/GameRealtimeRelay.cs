using Jagveer.Platform.Contracts.Problems;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Ayrport.Application.Common;
using Ayrport.Application.GameServices;
using Ayrport.Application.Players;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.GameServices;

/// <summary>PostgreSQL notifications fan out transient room events across API replicas.</summary>
public sealed class GameRealtimeRelay(IServiceScopeFactory scopes, TimeProvider clock, ILogger<GameRealtimeRelay> logger)
    : BackgroundService
{
    /// <summary>
    /// How long one successful access and room-membership check covers a live socket. Every relayed or sent event
    /// would otherwise cost a check (a control-plane call with a control plane), so a socket is rechecked at most this
    /// often, and heartbeats are served at most this often too. A lost publishing right, a removal or a moderator's decision
    /// therefore ends a socket at its first event at most this long after the change.
    /// </summary>
    public static readonly TimeSpan MembershipRecheck = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A socket in use is checked again this long before its last check runs out, while events go on, so that a slow answer
    /// doesn't hold up the game.
    /// </summary>
    private static readonly TimeSpan CheckAhead = MembershipRecheck / 2;

    private readonly LivePeers peers = new();

    /// <summary>An event as the players of a room get it: the data is the text that the sender's game sent.</summary>
    private sealed record RoomEvent(string Type, Guid RoomId, string PlayerId,
        [property: JsonConverter(typeof(GameJsonConverter))] JsonElement Data);

    /// <summary>
    /// What one socket may send: <see cref="GameRooms.MaxEventsPerSecond"/> over time, and <see cref="GameRooms.EventBurst"/>
    /// at once.
    /// </summary>
    internal sealed class Allowance(DateTimeOffset start)
    {
        private double left = GameRooms.EventBurst;
        private DateTimeOffset last = start;
        private DateTimeOffset? floodSince;

        /// <summary>The message is within the rate; otherwise it is dropped.</summary>
        public bool Take(DateTimeOffset now)
        {
            left = Math.Min(GameRooms.EventBurst, left + (now - last).TotalSeconds * GameRooms.MaxEventsPerSecond);
            last = now;
            // A second's worth in reserve: whatever was dropped before was a passing peak.
            if (left >= GameRooms.MaxEventsPerSecond) floodSince = null;
            if (left < 1)
            {
                floodSince ??= now;
                return false;
            }
            left--;
            return true;
        }

        /// <summary>The socket has been above the rate for longer than <see cref="GameRooms.FloodLimit"/>.</summary>
        public bool Flooded(DateTimeOffset now) => now - floodSince > GameRooms.FloodLimit;
    }

    /// <summary>
    /// The relay only reads from its connection, so it would never notice that the database is gone without closing it.
    /// </summary>
    private const int KeepAliveSeconds = 30;
    private volatile bool listening;
    public bool Available => listening;
    private const string ChannelName = "ayrport_realtime_v1";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
                // LISTEN owns one session for the life of the API. Count it separately
                // from the short-lived database work sharing the request pool.
                var settings = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString()) { Pooling = false, KeepAlive = KeepAliveSeconds };
                await using var connection = new NpgsqlConnection(settings.ConnectionString);
                await connection.OpenAsync(stoppingToken);
                connection.Notification += (_, notification) =>
                {
                    using var message = JsonDocument.Parse(notification.Payload);
                    peers.Deliver(message.RootElement.GetProperty("roomId").GetGuid(),
                        Encoding.UTF8.GetBytes(notification.Payload));
                };
                await using (var command = new NpgsqlCommand($"LISTEN {ChannelName}", connection))
                    await command.ExecuteNonQueryAsync(stoppingToken);
                listening = true;
                while (!stoppingToken.IsCancellationRequested) await connection.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Realtime notification connection interrupted"); }
            finally
            {
                listening = false;
                peers.EndAll();
            }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    /// <summary>
    /// Relays one socket's events until it closes or loses access. The caller has just checked the ticket's
    /// membership, which covers the first <see cref="MembershipRecheck"/>.
    /// </summary>
    public async Task Run(WebSocket socket, SocketTicket ticket, CancellationToken requestAborted)
    {
        var peer = new LivePeer(ticket.GameId, ticket.RoomId, ticket.Subject, ticket.Preview,
            clock.GetUtcNow() + MembershipRecheck);
        if (!peers.TryAdd(peer))
        {
            socket.Abort();
            return;
        }
        // Looked at after joining: a relay that stops later ends this socket with the others.
        if (!listening) peer.End();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"connected\"}"), WebSocketMessageType.Text, true, lifetime.Token);
            var send = Send(socket, peer, lifetime.Token);
            var receive = Receive(socket, peer, lifetime.Token);
            await Task.WhenAny(send, receive, peer.Ended);
            peer.End();
            lifetime.Cancel();
            socket.Abort();
            await Task.WhenAll(peer.Ended, send, receive);
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or GameServiceException or JsonException or InvalidOperationException)
        { /* A disconnect, invalid command or lost membership terminates this connection. */ }
        catch (System.Data.Common.DbException error)
        {
            logger.LogWarning(error, "Realtime database check failed. Closing the socket.");
        }
        catch (AccountsUnavailableException error)
        {
            // Nobody can say whether the player still has access, so the socket ends; the app reconnects.
            logger.LogWarning(error, "Realtime access check failed. Closing the socket.");
        }
        finally { lifetime.Cancel(); peers.Remove(peer); socket.Abort(); }
    }

    private async Task Send(WebSocket socket, LivePeer peer, CancellationToken ct)
    {
        await foreach (var message in peer.Events.ReadAllAsync(ct))
        {
            if (!await StillMemberAsync(peer, ct)) return;
            await socket.SendAsync(message, WebSocketMessageType.Text, true, ct);
        }
    }

    /// <summary>
    /// True while the last successful check covers the socket; otherwise waits for a new one. A failed or throwing check ends
    /// the socket (fail closed); only a recent success is ever reused.
    /// </summary>
    private async Task<bool> StillMemberAsync(LivePeer peer, CancellationToken ct)
    {
        var left = Interlocked.Read(ref peer.CheckedUntil) - clock.GetUtcNow().UtcTicks;
        if (left > CheckAhead.Ticks) return true;
        Task<bool> check;
        lock (peer)
        {
            if (peer.Check is not { IsCompleted: false }) peer.Check = CheckAsync(peer, ct);
            check = peer.Check;
        }
        return left > 0 || await check;
    }

    private async Task<bool> CheckAsync(LivePeer peer, CancellationToken ct)
    {
        // A waiter must never rely on an answer that is already stale when it arrives.
        var validUntil = clock.GetUtcNow() + MembershipRecheck;
        try
        {
            using var scope = scopes.CreateScope();
            if (await scope.ServiceProvider.GetRequiredService<IMediator>()
                    .Send(new IsRoomMemberQuery(peer.Caller, peer.Room), ct) && clock.GetUtcNow() < validUntil)
            {
                Interlocked.Exchange(ref peer.CheckedUntil, validUntil.UtcTicks);
                return true;
            }
            peer.End();
        }
        catch (Exception error)
        {
            peer.End(error);
        }
        return false;
    }

    private async Task Receive(WebSocket socket, LivePeer peer, CancellationToken ct)
    {
        var buffer = new byte[4096];
        var allowance = new Allowance(clock.GetUtcNow());
        while (!ct.IsCancellationRequested)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(35));
            var length = 0;
            WebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), timeout.Token);
                if (part.MessageType != WebSocketMessageType.Text) return;
                length += part.Count;
                if (length >= buffer.Length) return;
            } while (!part.EndOfMessage);
            var now = clock.GetUtcNow();
            var allowed = allowance.Take(now);
            if (allowance.Flooded(now)) return;
            using var document = JsonDocument.Parse(buffer.AsMemory(0, length), new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            GameServiceMethods.Keys(root, "type", "data");
            var type = GameServiceMethods.Text(root, "type");
            if (type == "ping")
            {
                // A heartbeat keeps the player in the room (as readRoom does, renewing their presence at most every 10
                // seconds) and is itself a full check. The app sends one every 20 seconds; more often than the recheck interval is ignored.
                if (now.UtcTicks < Interlocked.Read(ref peer.NextHeartbeat)) continue;
                Interlocked.Exchange(ref peer.NextHeartbeat, (now + MembershipRecheck).UtcTicks);
                using var heartbeat = scopes.CreateScope();
                if (!await heartbeat.ServiceProvider.GetRequiredService<IMediator>()
                        .Send(new RoomHeartbeatCommand(peer.Caller, peer.Room), ct)) return;
                Interlocked.Exchange(ref peer.CheckedUntil, (now + MembershipRecheck).UtcTicks);
                continue;
            }
            if (type != "event") return;
            if (!allowed) continue;
            if (!await StillMemberAsync(peer, ct)) return;
            using var scope = scopes.CreateScope();
            var data = GameServiceMethods.MessageData(root);
            var payload = JsonSerializer.Serialize(new RoomEvent("message", peer.Room,
                GamePlayerIds.For(peer.Caller.GameId, peer.Caller.Subject), data), JsonSerializerOptions.Web);
            // NOTIFY is transient. Durable moves use sendMessage/readRoom instead.
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_notify({ChannelName}, {payload})", ct);
        }
    }
}
