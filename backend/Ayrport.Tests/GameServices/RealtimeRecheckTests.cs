using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Ayrport.Api.GameServices;
using Ayrport.Application.Access;
using Ayrport.Application.GameServices;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.GameServices;

/// <summary>
/// A live socket rechecks access and room membership at most once per <see cref="GameRealtimeRelay.MembershipRecheck"/>
/// rather than for every event it sends and receives (each check is a control-plane call with a control plane), and
/// still ends at its first event after that interval once access is gone. A check never holds up the game's events while the
/// last one still counts.
/// </summary>
public sealed class RealtimeRecheckTests
{
    [PostgresFact]
    public async Task A_socket_rechecks_access_at_most_once_per_interval_and_still_fails_closed()
    {
        var connection = PostgresFactAttribute.ServerConnectionString;
        await using (var migration = new AyrportDbContext(
            new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(connection).Options))
            await migration.Database.MigrateAsync();
        var checks = new AccessChecks();
        var accounts = new TestAccounts();
        var workspace = accounts.Personal("realtime-player");
        accounts.Publish(workspace);
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Database"] = connection, ["Database:Migrate"] = "skip",
                ["Processing:Mode"] = "disabled",
                ["GameDelivery:RootDomain"] = "games.localhost",
                ["GameDelivery:Enabled"] = "true", ["GameDelivery:Scheme"] = "http",
                ["GameDelivery:AppOrigin"] = "http://localhost"
            }));
            builder.UseTestAccounts(accounts);
            builder.UseTestSubject("realtime-player");
            builder.ConfigureTestServices(services => services.AddSingleton<IWorkspaceEntitlements>(
                new CountingEntitlements(accounts, checks)));
        });
        var game = await SeedAsync(factory, workspace);
        try
        {
            var client = factory.CreateClient();
            async Task<JsonElement> Call(string method, object payload)
            {
                var response = await client.PostAsJsonAsync($"/api/games/{game}/services", new { method, payload });
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<JsonElement>();
            }
            var room = (await Call("createRoom", new { })).GetProperty("roomId").GetGuid();
            var ticket = (await Call("socketTicket", new { roomId = room })).GetProperty("ticket").GetString()!;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!factory.Services.GetRequiredService<GameRealtimeRelay>().Available)
                await Task.Delay(20, deadline.Token);
            var socketClient = factory.Server.CreateWebSocketClient();
            socketClient.ConfigureRequest = request => request.Headers["Origin"] = "http://localhost";
            using var socket = await socketClient.ConnectAsync(
                new Uri($"ws://localhost/api/games/{game}/rooms/{room}/socket"), deadline.Token);
            await socket.SendAsync(Encoding.UTF8.GetBytes(ticket), WebSocketMessageType.Text, true, deadline.Token);
            Assert.Contains("connected", await ReadAsync(socket, deadline.Token));

            // Ten events, each relayed back to the sender, and five heartbeats: 15 messages, under 20 a second.
            checks.Reset();
            for (var i = 0; i < 10; i++)
            {
                await SendAsync(socket, $"{{\"type\":\"event\",\"data\":{{\"n\":{i}}}}}", deadline.Token);
                if (i % 2 == 0) await SendAsync(socket, "{\"type\":\"ping\"}", deadline.Token);
            }
            for (var i = 0; i < 10; i++)
                Assert.Equal(i, JsonDocument.Parse(await ReadAsync(socket, deadline.Token)).RootElement
                    .GetProperty("data").GetProperty("n").GetInt32());
            // Each sent and each relayed event used to be checked (20 checks), and each heartbeat (5 more).
            Assert.True(checks.Count <= 2, $"{checks.Count} access checks within one interval");

            // What a game sends arrives to the letter, also a text cut in the middle of an emoji.
            const string cut = "{\"text\":\"cut \\ud83c\",\"n\":1.10}";
            await SendAsync(socket, $"{{\"type\":\"event\",\"data\":{cut}}}", deadline.Token);
            Assert.Contains($"\"data\":{cut}", await ReadAsync(socket, deadline.Token));

            // The next check starts while the last one still counts, so an answer that takes long holds up no event.
            await Task.Delay(GameRealtimeRelay.MembershipRecheck / 2 + TimeSpan.FromMilliseconds(200), deadline.Token);
            checks.Reset();
            checks.Answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            for (var i = 20; i < 25; i++)
            {
                await SendAsync(socket, $"{{\"type\":\"event\",\"data\":{{\"n\":{i}}}}}", deadline.Token);
                Assert.Contains($"\"n\":{i}", await ReadAsync(socket, deadline.Token));
            }
            Assert.Equal(1, checks.Count);
            checks.Answer.SetResult();

            // Access ends. Within the interval an event may still pass (the documented bound); after it, the next
            // event is checked, refused and ends the socket.
            await using (var scope = factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().Games.Where(g => g.Id == game)
                    .ExecuteUpdateAsync(set => set.SetProperty(g => g.HiddenAt, DateTimeOffset.UtcNow), deadline.Token);
            await Task.Delay(GameRealtimeRelay.MembershipRecheck + TimeSpan.FromMilliseconds(500), deadline.Token);
            await SendAsync(socket, "{\"type\":\"event\",\"data\":{\"n\":99}}", deadline.Token);
            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                var message = await ReadAsync(socket, deadline.Token);
                Assert.DoesNotContain("99", message);
            });
        }
        finally
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            await db.Games.Where(x => x.Id == game).ExecuteDeleteAsync();
        }
    }

    /// <summary>
    /// 20 events a second for as long as the player likes, with the stalls of a phone network, which delivers everything it
    /// held at once.
    /// </summary>
    [Theory]
    [InlineData(10, 1.2)]
    [InlineData(15, 2)]
    [InlineData(20, 0)]
    [InlineData(20, 1.5)]
    public void Ordinary_play_loses_no_event(int perSecond, double stallSeconds)
    {
        var start = new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
        var allowance = new GameRealtimeRelay.Allowance(start);
        for (var i = 1; i <= perSecond * 120; i++)
        {
            var sent = (double)i / perSecond;
            // Every 20 seconds the network holds what is sent, and then delivers it together.
            var held = sent % 20 < stallSeconds ? Math.Floor(sent / 20) * 20 + stallSeconds : sent;
            var now = start.AddSeconds(held);
            Assert.True(allowance.Take(now), $"Event {i} was dropped.");
            Assert.False(allowance.Flooded(now));
        }
    }

    [Fact]
    public void A_flood_is_cut_to_the_rate_and_then_ends_the_connection()
    {
        var start = new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
        var allowance = new GameRealtimeRelay.Allowance(start);
        var (delivered, seconds) = (0, 0d);
        for (var i = 1; !allowance.Flooded(start.AddSeconds(seconds)); i++)
        {
            seconds = i / 100d;
            if (allowance.Take(start.AddSeconds(seconds))) delivered++;
            Assert.True(seconds < 60, "The flood never ends.");
        }
        Assert.InRange(seconds, GameRooms.FloodLimit.TotalSeconds, GameRooms.FloodLimit.TotalSeconds + 2);
        Assert.InRange(delivered, 1, GameRooms.EventBurst + (seconds + 1) * GameRooms.MaxEventsPerSecond);

        // A peak that ends in time is forgotten.
        var passing = new GameRealtimeRelay.Allowance(start);
        for (var i = 0; i < 200; i++) passing.Take(start);
        Assert.True(passing.Take(start.AddSeconds(5)));
        Assert.False(passing.Flooded(start.AddSeconds(30)));
    }

    private static Task SendAsync(WebSocket socket, string text, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);

    private static async Task<string> ReadAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[4096];
        var read = await socket.ReceiveAsync(buffer, ct);
        if (read.MessageType == WebSocketMessageType.Close) throw new WebSocketException("closed");
        return Encoding.UTF8.GetString(buffer, 0, read.Count);
    }

    private static async Task<Guid> SeedAsync(WebApplicationFactory<Program> factory, string workspace)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        var now = DateTimeOffset.UtcNow;
        var game = Guid.NewGuid();
        var release = Guid.NewGuid();
        db.Games.Add(new() { Id = game, WorkspaceId = workspace, Slug = "realtime-" + game.ToString("N"), Title = "Test",
            Description = "Test", Audience = GameAudience.Team, IsPublished = true, ActiveReleaseId = release,
            CreatedAt = now, UpdatedAt = now });
        db.GameReleases.Add(new() { Id = release, GameId = game, Sha256 = new string('a', 64), StorageKey = "test",
            IsValidated = true,
            ArtifactJson = Ayrport.Application.Works.ArtifactOutput.DefaultManifest, CreatedAt = now, ValidatedAt = now });
        await db.SaveChangesAsync();
        return game;
    }

    private sealed class AccessChecks
    {
        private int count;
        public int Count => Volatile.Read(ref count);
        public void Increment() => Interlocked.Increment(ref count);

        /// <summary>What an answer waits for, when it has to take long.</summary>
        public TaskCompletionSource? Answer { get; set; }
        public void Reset() => Interlocked.Exchange(ref count, 0);
    }

    /// <summary>Counts entitlement lookups, the part of an access check a control plane answers.</summary>
    private sealed class CountingEntitlements(IWorkspaceEntitlements inner, AccessChecks checks) : IWorkspaceEntitlements
    {
        public async Task<PublishingEntitlement?> GetAsync(string workspaceId, CancellationToken cancellationToken = default)
        {
            checks.Increment();
            if (checks.Answer is { } answer) await answer.Task.WaitAsync(cancellationToken);
            return await inner.GetAsync(workspaceId, cancellationToken);
        }
    }
}
