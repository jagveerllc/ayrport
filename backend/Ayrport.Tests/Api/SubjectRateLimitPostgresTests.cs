using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ayrport.Application.Common;
using Ayrport.Api.Delivery;
using Ayrport.Api.Startup;
using Ayrport.Domain.Access;
using Ayrport.Application.WorkServices;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Api;

/// <summary>
/// A ticket redemption on a work's origin and a work-services WebSocket handshake carry no token, so their routes'
/// policies can only count an address. Once the launch or the socket ticket names the player, each counts for that
/// player (30 a minute), so everyone behind one proxy or NAT keeps their own allowance; an anonymous launch counts
/// for its address. Work file requests count per launch on the route and, once the session names the launch, for its
/// player across all their launches.
/// </summary>
public sealed class SubjectRateLimitPostgresTests
{
    private const string Shared = "203.0.113.9";

    [PostgresFact]
    public async Task Ticket_redemptions_count_for_the_launchs_player_or_an_anonymous_launchs_address()
    {
        await using var fixture = await Fixture.CreateAsync();
        var ada = await fixture.LaunchesAsync("ada", SubjectRateLimits.SessionsPerMinute + 1);
        var grace = await fixture.LaunchesAsync("grace", 1);
        var anonymous = await fixture.LaunchesAsync(null, SubjectRateLimits.SessionsPerMinute + 2);

        foreach (var (launch, ticket) in ada.Take(SubjectRateLimits.SessionsPerMinute))
            Assert.NotEqual(HttpStatusCode.TooManyRequests, await fixture.RedeemAsync(launch, ticket, Shared));
        var (lastLaunch, lastTicket) = ada[^1];
        Assert.Equal(HttpStatusCode.TooManyRequests, await fixture.RedeemAsync(lastLaunch, lastTicket, Shared));
        // Refused before anything else: the ticket stays unused.
        Assert.Null((await fixture.LaunchAsync(lastLaunch)).RedeemedAt);

        // Another player behind the same address, and anonymous launches from it, have their own allowances.
        Assert.NotEqual(HttpStatusCode.TooManyRequests,
            await fixture.RedeemAsync(grace[0].Launch, grace[0].Ticket, Shared));
        foreach (var (launch, ticket) in anonymous.Take(SubjectRateLimits.SessionsPerMinute))
            Assert.NotEqual(HttpStatusCode.TooManyRequests, await fixture.RedeemAsync(launch, ticket, Shared));
        Assert.Equal(HttpStatusCode.TooManyRequests,
            await fixture.RedeemAsync(anonymous[^2].Launch, anonymous[^2].Ticket, Shared));
        Assert.NotEqual(HttpStatusCode.TooManyRequests,
            await fixture.RedeemAsync(anonymous[^1].Launch, anonymous[^1].Ticket, "198.51.100.4"));
    }

    [PostgresFact]
    public async Task Socket_handshakes_count_for_the_tickets_player()
    {
        await using var fixture = await Fixture.CreateAsync();
        var room = await fixture.RoomAsync();
        var ada = await fixture.SocketTicketsAsync(room, "ada", SubjectRateLimits.SocketsPerMinute + 1);
        var grace = await fixture.SocketTicketsAsync(room, "grace", 1);

        foreach (var ticket in ada.Take(SubjectRateLimits.SocketsPerMinute))
            Assert.Null(await fixture.ConnectAsync(room, ticket));
        // Over the limit: a policy-violation close, and the ticket stays unused.
        Assert.Equal("PolicyViolation: rate-limited", await fixture.ConnectAsync(room, ada[^1]));
        Assert.True(await fixture.TicketExistsAsync(ada[^1]));
        Assert.False(await fixture.TicketExistsAsync(ada[0]));

        Assert.Null(await fixture.ConnectAsync(room, grace[0]));
        Assert.False(await fixture.TicketExistsAsync(grace[0]));
    }

    [PostgresFact]
    public async Task Work_file_requests_count_for_the_launchs_player_across_all_their_launches()
    {
        // A small allowance that doesn't refill while the test runs; the real one is pinned in WorkFileRateLimitTests.
        const int burst = 4;
        await using var fixture = await Fixture.CreateAsync(new SubjectRateLimits(burst, 1, TimeSpan.FromHours(1)));
        var ada = await fixture.SessionsAsync("ada", 2);
        var grace = await fixture.SessionsAsync("grace", 1);
        var anonymous = await fixture.SessionsAsync(null, 2);

        // Ada's two launches share one allowance, though each launch's own (2,000) is nowhere near used.
        for (var i = 0; i < burst; i++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests, await fixture.FileAsync(ada[i % 2], Shared));
        Assert.Equal(HttpStatusCode.TooManyRequests, await fixture.FileAsync(ada[0], Shared));
        Assert.Equal(HttpStatusCode.TooManyRequests, await fixture.FileAsync(ada[1], Shared, HttpMethod.Get));
        // A signed-in player counts by subject, from any address.
        Assert.Equal(HttpStatusCode.TooManyRequests, await fixture.FileAsync(ada[1], "198.51.100.4"));

        // Another player behind the same address has her own allowance; anonymous launches count for their address.
        Assert.NotEqual(HttpStatusCode.TooManyRequests, await fixture.FileAsync(grace[0], Shared));
        for (var i = 0; i < burst; i++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests, await fixture.FileAsync(anonymous[i % 2], Shared));
        Assert.Equal(HttpStatusCode.TooManyRequests, await fixture.FileAsync(anonymous[0], Shared));
        Assert.NotEqual(HttpStatusCode.TooManyRequests, await fixture.FileAsync(anonymous[1], "198.51.100.4"));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required WebApplicationFactory<Program> Factory { get; init; }
        public required HttpClient Client { get; init; }
        public required Guid Work { get; init; }
        public required Guid Release { get; init; }
        public required string Workspace { get; init; }

        public static async Task<Fixture> CreateAsync(SubjectRateLimits? limits = null)
        {
            var connection = PostgresFactAttribute.ServerConnectionString;
            await using (var migration = new AyrportDbContext(
                new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(connection).Options))
                await migration.Database.MigrateAsync();
            var accounts = new TestAccounts();
            var workspace = accounts.Team("rate-limits", "publisher");
            accounts.Publish(workspace);
            // The real host with its live relay (the services tests' setup), requests arriving from loopback (a
            // trusted proxy) so X-Forwarded-For sets the client address.
            var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:Database"] = connection, ["Database:Migrate"] = "skip",
                        ["Processing:Mode"] = "disabled",
                        ["WorkDelivery:RootDomain"] = "games.localhost",
                        ["WorkDelivery:Enabled"] = "true", ["WorkDelivery:Scheme"] = "http",
                        ["WorkDelivery:AppOrigin"] = "http://localhost"
                    }));
                builder.UseTestAccounts(accounts);
                builder.UseTestSubject(null);
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IStartupFilter, LoopbackPeer>();
                    if (limits is not null)
                        services.AddSingleton(limits);
                });
            });
            Guid work;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
                work = await PlayableWorks.SeedAsync(db, workspace, WorkAudience.Public);
            }
            var release = await Db(factory, db => db.Works.Where(g => g.Id == work)
                .Select(g => g.ActiveReleaseId!.Value).SingleAsync());
            return new Fixture
            {
                Factory = factory, Client = factory.CreateClient(), Work = work, Release = release,
                Workspace = workspace
            };
        }

        private static async Task<T> Db<T>(WebApplicationFactory<Program> factory,
            Func<AyrportDbContext, Task<T>> action)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<AyrportDbContext>());
        }

        private Task<T> Db<T>(Func<AyrportDbContext, Task<T>> action) => Db(Factory, action);

        /// <summary>Unredeemed launches of the work for <paramref name="subject"/> (null: anonymous).</summary>
        public Task<List<(Guid Launch, string Ticket)>> LaunchesAsync(string? subject, int count) => Db(async db =>
        {
            var launches = new List<(Guid, string)>();
            for (var i = 0; i < count; i++)
            {
                var ticket = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                var id = Guid.NewGuid();
                db.WorkLaunches.Add(new WorkLaunchRecord
                {
                    Id = id, WorkId = Work, ReleaseId = Release, Subject = subject, TicketHash = Sha256(ticket),
                    TicketExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2)
                });
                launches.Add((id, ticket));
            }
            await db.SaveChangesAsync();
            return launches;
        });

        /// <summary>Redeemed launches of the work for <paramref name="subject"/> (null: anonymous), with their sessions.</summary>
        public Task<List<(Guid Launch, string Session)>> SessionsAsync(string? subject, int count) => Db(async db =>
        {
            var sessions = new List<(Guid, string)>();
            for (var i = 0; i < count; i++)
            {
                var session = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                var id = Guid.NewGuid();
                db.WorkLaunches.Add(new WorkLaunchRecord
                {
                    Id = id, WorkId = Work, ReleaseId = Release, Subject = subject,
                    TicketHash = Sha256(Guid.NewGuid().ToString()), TicketExpiresAt = DateTimeOffset.UtcNow,
                    RedeemedAt = DateTimeOffset.UtcNow, SessionHash = Sha256(session),
                    SessionExpiresAt = DateTimeOffset.UtcNow.AddHours(2)
                });
                sessions.Add((id, session));
            }
            await db.SaveChangesAsync();
            return sessions;
        });

        /// <summary>A work file request on the launch's origin with its session cookie, from <paramref name="address"/>.</summary>
        public async Task<HttpStatusCode> FileAsync((Guid Launch, string Session) session, string address,
            HttpMethod? method = null)
        {
            using var request = new HttpRequestMessage(method ?? HttpMethod.Head, "/index.html");
            request.Headers.Host = $"g-l{session.Launch:N}.games.localhost";
            request.Headers.Add("Cookie", "ayrport-work=" + session.Session);
            request.Headers.Add("X-Forwarded-For", address);
            using var response = await Client.SendAsync(request);
            return response.StatusCode;
        }

        public Task<WorkLaunchRecord> LaunchAsync(Guid id) =>
            Db(db => db.WorkLaunches.AsNoTracking().SingleAsync(l => l.Id == id));

        public async Task<HttpStatusCode> RedeemAsync(Guid launch, string ticket, string address)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, LaunchPages.Session)
            {
                Content = JsonContent.Create(new { ticket })
            };
            request.Headers.Host = $"g-l{launch:N}.games.localhost";
            request.Headers.Add("X-Forwarded-For", address);
            using var response = await Client.SendAsync(request);
            return response.StatusCode;
        }

        /// <summary>A room nobody has joined, so an accepted handshake ends right after it uses its ticket.</summary>
        public Task<Guid> RoomAsync() => Db(async db =>
        {
            var room = new WorkRoomRecord
            {
                Id = Guid.NewGuid(), WorkId = Work, Creator = "nobody",
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(1)
            };
            db.WorkRooms.Add(room);
            await db.SaveChangesAsync();
            return room.Id;
        });

        public Task<List<string>> SocketTicketsAsync(Guid room, string subject, int count) => Db(async db =>
        {
            var tickets = new List<string>();
            for (var i = 0; i < count; i++)
            {
                var ticket = SecretTokens.Create("");
                db.WorkSocketTickets.Add(new WorkSocketTicketRecord
                {
                    Hash = SecretTokens.Hash(ticket), WorkId = Work, RoomId = room, Subject = subject,
                    ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2)
                });
                tickets.Add(ticket);
            }
            await db.SaveChangesAsync();
            return tickets;
        });

        public Task<bool> TicketExistsAsync(string ticket) => Db(db =>
            db.WorkSocketTickets.AnyAsync(t => t.Hash == SecretTokens.Hash(ticket)));

        /// <summary>Opens a socket and sends the ticket: the server's close status and reason, if any.</summary>
        public async Task<string?> ConnectAsync(Guid room, string ticket)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var client = Factory.Server.CreateWebSocketClient();
            client.ConfigureRequest = request => request.Headers["Origin"] = "http://localhost";
            using var socket = await client.ConnectAsync(
                new Uri($"ws://localhost/api/works/{Work}/rooms/{room}/socket"), deadline.Token);
            await socket.SendAsync(Encoding.UTF8.GetBytes(ticket), WebSocketMessageType.Text, true, deadline.Token);
            try
            {
                var read = await socket.ReceiveAsync(new byte[256], deadline.Token);
                return read.MessageType == WebSocketMessageType.Close && read.CloseStatus is { } status
                    ? $"{status}: {read.CloseStatusDescription}"
                    : null;
            }
            catch (Exception error) when (error is WebSocketException or IOException or OperationCanceledException)
            {
                return null; // accepted, then ended: not a member of the room
            }
        }

        private static string Sha256(string value) =>
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

        public async ValueTask DisposeAsync()
        {
            await Db(db => db.Works.Where(g => g.Id == Work).ExecuteDeleteAsync());
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }

    private sealed class LoopbackPeer : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Loopback;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
