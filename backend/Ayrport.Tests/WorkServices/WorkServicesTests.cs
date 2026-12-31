using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Ayrport.Api.WorkServices;
using Ayrport.Application.Common;
using Ayrport.Application.WorkServices;
using Ayrport.Application.Players;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Jagveer.Platform.Runtime.SignIn;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ayrport.Tests.WorkServices;

public sealed class WorkServicesTests
{
    [Theory]
    [InlineData("board")]
    [InlineData("first_lap")]
    public void Names_never_end_in_a_line_break(string name)
    {
        Assert.True(Ayrport.Application.WorkServices.WorkScores.IsBoardKey(name));
        Assert.False(Ayrport.Application.WorkServices.WorkScores.IsBoardKey(name + "\n"));
        Assert.True(Ayrport.Application.WorkServices.WorkAchievements.IsId(name));
        Assert.False(Ayrport.Application.WorkServices.WorkAchievements.IsId(name + "\n"));
    }

    [PostgresFact]
    public async Task Preferences_are_durable_isolated_atomically_patched_bounded_and_separate_from_progress()
    {
        var connection = PostgresFactAttribute.ServerConnectionString;
        await using var fixture = await Fixture.Create(connection);
        await using var otherWork = await Fixture.Create(connection, fixture.Accounts);
        using var replica = Factory(connection, fixture.Accounts, "player-one");
        using var otherPlayer = Factory(connection, fixture.Accounts, "player-two");
        using var anonymous = Factory(connection, fixture.Accounts, "unused", anonymous: true);
        var first = fixture.Factory.CreateClient();
        var secondTab = replica.CreateClient();
        var secondPlayer = otherPlayer.CreateClient();
        var path = $"/api/works/{fixture.Work}/services";
        foreach (var method in new[] { "loadPreferences", "updatePreferences" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.CreateClient().PostAsJsonAsync(path,
                new { method, payload = method == "loadPreferences" ? (object)new { } : new { patch = new { muted = true } } })).StatusCode);
        async Task<JsonElement> Call(HttpClient client, string method, object payload, string? route = null)
        {
            var response = await client.PostAsJsonAsync(route ?? path, new { method, payload });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var empty = await Call(first, "loadPreferences", new { });
        Assert.Equal("{}", empty.GetProperty("data").GetRawText());
        Assert.Equal(0, empty.GetProperty("revision").GetInt64());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("updatedAt").ValueKind);
        // First-write races exercise the same lock as existing-document merges, across replicas.
        await Task.WhenAll(
            Call(first, "updatePreferences", new { patch = new { musicVolume = 0.25 } }),
            Call(secondTab, "updatePreferences", new { patch = new { brightness = 1.1 } }));
        var saved = await Call(secondTab, "loadPreferences", new { });
        Assert.Equal(0.25, saved.GetProperty("data").GetProperty("musicVolume").GetDouble());
        Assert.Equal(1.1, saved.GetProperty("data").GetProperty("brightness").GetDouble());
        Assert.Equal(2, saved.GetProperty("revision").GetInt64());
        Assert.DoesNotContain("player-one", saved.GetRawText());
        var repeated = await Call(first, "updatePreferences", new { patch = new { musicVolume = 0.25 } });
        Assert.Equal(saved.GetProperty("revision").GetInt64(), repeated.GetProperty("revision").GetInt64());
        Assert.Equal(saved.GetProperty("updatedAt").GetString(), repeated.GetProperty("updatedAt").GetString());
        var preview = await Call(first, "loadPreferences", new { }, path + "?preview=true");
        Assert.True(JsonElement.DeepEquals(saved, preview));
        Assert.Equal("{}", (await Call(secondPlayer, "loadPreferences", new { })).GetProperty("data").GetRawText());
        Assert.Equal("{}", (await Call(first, "loadPreferences", new { }, $"/api/works/{otherWork.Work}/services")).GetProperty("data").GetRawText());
        await Call(secondPlayer, "updatePreferences", new { patch = new { musicVolume = 0.9 } });
        Assert.Equal(0.25, (await Call(first, "loadPreferences", new { })).GetProperty("data").GetProperty("musicVolume").GetDouble());
        Assert.Equal(HttpStatusCode.BadRequest, (await first.PostAsJsonAsync(path, new
        { method = "updatePreferences", payload = new { patch = new { muted = true }, subject = "player-two" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await first.PostAsJsonAsync(path, new
        { method = "loadPreferences", payload = new { workId = otherWork.Work } })).StatusCode);
        var reset = await Call(first, "updatePreferences", new { patch = new { musicVolume = (double?)null, muted = true } });
        Assert.False(reset.GetProperty("data").TryGetProperty("musicVolume", out _));
        Assert.Equal(1.1, reset.GetProperty("data").GetProperty("brightness").GetDouble());
        // The merged object, not only each individual patch, must fit the limits.
        await Call(first, "updatePreferences", new { patch = Enumerable.Range(0, 30).ToDictionary(i => "k" + i, i => i) });
        var beforeRejected = await Call(first, "loadPreferences", new { });
        Assert.Equal(HttpStatusCode.BadRequest, (await first.PostAsJsonAsync(path, new
        { method = "updatePreferences", payload = new { patch = new { overflow = true } } })).StatusCode);
        Assert.True(JsonElement.DeepEquals(beforeRejected, await Call(first, "loadPreferences", new { })));
        await Call(secondPlayer, "updatePreferences", new { patch = Enumerable.Range(0, 16).ToDictionary(i => "label" + i, _ => new string('a', 128)) });
        var beforeOversized = await Call(secondPlayer, "loadPreferences", new { });
        Assert.Equal(HttpStatusCode.BadRequest, (await secondPlayer.PostAsJsonAsync(path, new
        { method = "updatePreferences", payload = new { patch = Enumerable.Range(16, 15).ToDictionary(i => "label" + i, _ => new string('b', 128)) } })).StatusCode);
        Assert.True(JsonElement.DeepEquals(beforeOversized, await Call(secondPlayer, "loadPreferences", new { })));
        // Settings neither create progress slots nor overwrite an existing saved run.
        var slots = await first.GetFromJsonAsync<JsonElement[]>($"/api/works/{fixture.Work}/saves");
        Assert.NotNull(slots);
        Assert.Empty(slots);
        // Existing save creation requires an explicit create-only precondition.
        using var saveRequest = new HttpRequestMessage(HttpMethod.Put, $"/api/works/{fixture.Work}/saves/main")
        { Content = JsonContent.Create(new { data = new { level = 7 } }) };
        saveRequest.Headers.TryAddWithoutValidation("If-None-Match", "*");
        var createdSave = await first.SendAsync(saveRequest);
        Assert.True(createdSave.IsSuccessStatusCode, await createdSave.Content.ReadAsStringAsync());
        await Call(first, "updatePreferences", new { patch = new { brightness = 0.8 } });
        var progress = await first.GetFromJsonAsync<JsonElement>($"/api/works/{fixture.Work}/saves/main");
        Assert.Equal(7, progress.GetProperty("data").GetProperty("level").GetInt32());
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        Assert.Equal(1, await db.WorkSaves.CountAsync(row => row.WorkId == fixture.Work && row.Subject == "player-one"));
        await db.Works.Where(row => row.Id == fixture.Work).ExecuteUpdateAsync(update => update.SetProperty(row => row.HiddenAt, DateTimeOffset.UtcNow));
        foreach (var method in new[] { "loadPreferences", "updatePreferences" })
            Assert.Equal(HttpStatusCode.NotFound, (await first.PostAsJsonAsync(path, new { method, payload = new { patch = new { muted = false } } })).StatusCode);
    }

    [PostgresFact]
    public async Task Scores_rooms_and_preview_are_scoped_bounded_and_recheck_access()
    {
        var connection = PostgresFactAttribute.ServerConnectionString;
        await using var fixture = await Fixture.Create(connection);
        var first = fixture.Factory.CreateClient();
        using var otherFactory = Factory(connection, fixture.Accounts, "player-two");
        var second = otherFactory.CreateClient();
        var path = $"/api/works/{fixture.Work}/services";
        async Task<JsonElement> Call(HttpClient client, string method, object payload, bool preview = false)
        {
            var response = await client.PostAsJsonAsync(path + (preview ? "?preview=true" : ""), new { method, payload });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var one = await Call(first, "getPlayer", new { });
        var two = await Call(second, "getPlayer", new { });
        Assert.NotEqual(one.GetProperty("playerId").GetString(), two.GetProperty("playerId").GetString());
        Assert.DoesNotContain("player-one", one.GetRawText());
        // A player's score never puts a board on the work's page; its editor's preview makes the ones that the work uses.
        var unknown = await second.PostAsJsonAsync(path, new { method = "submitScore", payload = new { board = "main", score = 20 } });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Contains("unknown-board", await unknown.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await second.PostAsJsonAsync(path + "?preview=true",
            new { method = "submitScore", payload = new { board = "main", score = 20 } })).StatusCode);
        await Call(first, "submitScore", new { board = "main", score = 999 }, true);
        await Call(first, "submitScore", new { board = "main", score = 10 });
        await Call(first, "submitScore", new { board = "main", score = 3 });
        await Task.WhenAll(Enumerable.Range(11, 5).Select(score => Call(first, "submitScore", new { board = "main", score })));
        await Call(second, "submitScore", new { board = "main", score = 20 });
        Assert.Equal(15, (await Call(first, "myScore", new { board = "main" })).GetProperty("score").GetInt64());
        var board = await Call(first, "leaderboard", new { board = "main" });
        Assert.Equal(20, board.GetProperty("entries")[0].GetProperty("score").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, (await first.PostAsJsonAsync(path, new { method = "submitScore", payload = new { board = "main", score = 8, subject = "player-two" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await first.PostAsJsonAsync(path, new { method = "submitScore", payload = new { board = "main", score = "invalid" } })).StatusCode);
        var room = await Call(first, "createRoom", new { });
        var roomId = room.GetProperty("roomId").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await second.PostAsJsonAsync(path, new { method = "readRoom", payload = new { roomId } })).StatusCode);
        await Call(second, "joinRoom", new { roomId });
        await Call(second, "sendMessage", new { roomId, requestId = "move-1", data = new { move = 1 } });
        await Call(second, "sendMessage", new { roomId, requestId = "move-1", data = new { move = 1 } });
        var snapshot = await Call(first, "readRoom", new { roomId, after = 0 });
        Assert.Equal(1, snapshot.GetProperty("messages").GetArrayLength());
        Assert.Equal(two.GetProperty("playerId").GetString(), snapshot.GetProperty("messages")[0].GetProperty("playerId").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await second.PostAsJsonAsync(path, new { method = "sendMessage", payload = new { roomId, requestId = "move-1", data = new { move = 2 } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await second.PostAsJsonAsync(path, new { method = "sendMessage", payload = new { roomId, requestId = "big", data = new { text = new string('x', 2100) } } })).StatusCode);
        for (var i = 0; i < 65; i++) await Call(second, "sendMessage", new { roomId, requestId = "move-" + (i + 2), data = new { move = i } });
        snapshot = await Call(first, "readRoom", new { roomId, after = 0 });
        Assert.Equal(64, snapshot.GetProperty("messages").GetArrayLength());
        Assert.True(snapshot.GetProperty("resetRequired").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await first.PostAsJsonAsync(path + "?preview=true", new { method = "joinRoom", payload = new { roomId } })).StatusCode);
        await Call(second, "leaveRoom", new { roomId });
        Assert.Equal(HttpStatusCode.NotFound, (await second.PostAsJsonAsync(path, new { method = "sendMessage", payload = new { roomId, requestId = "left", data = new { move = 1 } } })).StatusCode);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
        await db.Works.Where(x => x.Id == fixture.Work).ExecuteUpdateAsync(s => s.SetProperty(x => x.HiddenAt, DateTimeOffset.UtcNow));
        Assert.Equal(HttpStatusCode.NotFound, (await first.PostAsJsonAsync(path, new { method = "leaderboard", payload = new { board = "main" } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await first.PostAsJsonAsync(path, new { method = "readRoom", payload = new { roomId } })).StatusCode);
    }

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Database_failure_after_upgrade_aborts_the_socket_without_escaping(bool failOnRedemption)
    {
        var connection = PostgresFactAttribute.ServerConnectionString;
        await using var fixture = await Fixture.Create(connection);
        var tickets = new FailingTickets(failOnRedemption);
        var probe = new RequestProbe();
        await using var factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<ISocketTicketStore>(tickets);
            services.AddSingleton<IStartupFilter>(probe);
        }));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!factory.Services.GetRequiredService<WorkRealtimeRelay>().Available)
            await Task.Delay(20, deadline.Token);
        var client = factory.Server.CreateWebSocketClient();
        client.ConfigureRequest = request => request.Headers["Origin"] = "http://localhost";
        using var socket = await client.ConnectAsync(
            new Uri($"ws://localhost/api/works/{fixture.Work}/rooms/{Guid.NewGuid()}/socket"), deadline.Token);
        await socket.SendAsync(Encoding.UTF8.GetBytes(new string('a', 43)), WebSocketMessageType.Text, true, deadline.Token);
        // Both an abort and an uncaught exception disconnect the peer. Check the server pipeline too.
        await probe.Completed.Task.WaitAsync(deadline.Token);
        Assert.Equal(1, tickets.Lookups);
        Assert.Equal(failOnRedemption ? 1 : 0, tickets.Redemptions);
        await Assert.ThrowsAnyAsync<Exception>(() => socket.ReceiveAsync(new ArraySegment<byte>(new byte[128]), deadline.Token));
        Assert.False(deadline.IsCancellationRequested);
    }

    private sealed class RequestProbe : IStartupFilter
    {
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, run) =>
            {
                try { await run(context); Completed.TrySetResult(); }
                catch (Exception error) { Completed.TrySetException(error); throw; }
            });
            next(app);
        };
    }

    private sealed class FailingTickets(bool failOnRedemption) : ISocketTicketStore
    {
        public int Lookups { get; private set; }
        public int Redemptions { get; private set; }

        public Task<SocketTicket?> FindAsync(string hash, Guid workId, Guid roomId, DateTimeOffset now,
            CancellationToken ct = default)
        {
            Lookups++;
            if (!failOnRedemption) throw new Npgsql.NpgsqlException("Unavailable");
            return Task.FromResult<SocketTicket?>(new(hash, workId, roomId, "player-one", false, now));
        }

        public Task<bool> RedeemAsync(string hash, DateTimeOffset now, CancellationToken ct = default)
        {
            Redemptions++;
            throw new Npgsql.NpgsqlException("Unavailable");
        }
    }

    [PostgresFact]
    public async Task Realtime_fans_out_across_replicas_and_tickets_are_single_use()
    {
        var connection = PostgresFactAttribute.ServerConnectionString;
        await using var fixture = await Fixture.Create(connection);
        using var replica = Factory(connection, fixture.Accounts, "player-two");
        var second = replica.CreateClient();
        var first = fixture.Factory.CreateClient();
        var path = $"/api/works/{fixture.Work}/services";
        async Task<JsonElement> Call(HttpClient client, string method, object payload)
        {
            var response = await client.PostAsJsonAsync(path, new { method, payload }); response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var room = (await Call(first, "createRoom", new { })).GetProperty("roomId").GetGuid();
        await Call(second, "joinRoom", new { roomId = room });
        var token1 = (await Call(first, "socketTicket", new { roomId = room })).GetProperty("ticket").GetString()!;
        var token2 = (await Call(second, "socketTicket", new { roomId = room })).GetProperty("ticket").GetString()!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!fixture.Factory.Services.GetRequiredService<WorkRealtimeRelay>().Available || !replica.Services.GetRequiredService<WorkRealtimeRelay>().Available)
            await Task.Delay(20, deadline.Token);
        async Task<WebSocket> Connect(WebApplicationFactory<Program> factory, string token)
        {
            var client = factory.Server.CreateWebSocketClient();
            client.ConfigureRequest = request => request.Headers["Origin"] = "http://localhost";
            var socket = await client.ConnectAsync(new Uri($"ws://localhost/api/works/{fixture.Work}/rooms/{room}/socket"), deadline.Token);
            await socket.SendAsync(Encoding.UTF8.GetBytes(token), WebSocketMessageType.Text, true, deadline.Token);
            return socket;
        }
        async Task<string> Read(WebSocket socket)
        {
            var buffer = new byte[4096];
            var read = await socket.ReceiveAsync(buffer, deadline.Token);
            return Encoding.UTF8.GetString(buffer, 0, read.Count);
        }
        using var a = await Connect(fixture.Factory, token1);
        using var b = await Connect(replica, token2);
        Assert.Contains("connected", await Read(a)); Assert.Contains("connected", await Read(b));
        await a.SendAsync(Encoding.UTF8.GetBytes("{\"type\":\"event\",\"data\":{\"x\":42}}"), WebSocketMessageType.Text, true, deadline.Token);
        var received = JsonDocument.Parse(await Read(b)).RootElement;
        Assert.Equal(42, received.GetProperty("data").GetProperty("x").GetInt32());
        Assert.Equal(WorkPlayerIds.For(fixture.Work, "player-one"), received.GetProperty("playerId").GetString());
        using var replay = await Connect(replica, token1);
        await Assert.ThrowsAnyAsync<Exception>(() => Read(replay));
        a.Abort(); b.Abort();
    }

    private static WebApplicationFactory<Program> Factory(string connection, TestAccounts accounts, string subject,
        bool anonymous = false) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = connection, ["Database:Migrate"] = "skip",
            ["Processing:Mode"] = "disabled",
            ["WorkDelivery:RootDomain"] = "games.localhost", ["WorkDelivery:Enabled"] = "true",
            ["WorkDelivery:Scheme"] = "http", ["WorkDelivery:AppOrigin"] = "http://localhost"
        }));
        builder.UseTestAccounts(accounts);
        builder.UseTestSubject(anonymous ? null : subject);
    });

    private sealed record Fixture(WebApplicationFactory<Program> Factory, TestAccounts Accounts, Guid Work) : IAsyncDisposable
    {
        public static async Task<Fixture> Create(string connection, TestAccounts? shared = null)
        {
            await using var migration = new AyrportDbContext(new DbContextOptionsBuilder<AyrportDbContext>().UseNpgsql(connection).Options);
            await migration.Database.MigrateAsync();
            var accounts = shared ?? new TestAccounts();
            var workspace = accounts.Personal("player-one");
            accounts.Publish(workspace);
            await migration.KnowAsync(workspace, "player-one", accounts.Handle("player-one"));
            var factory = WorkServicesTests.Factory(connection, accounts, "player-one");
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            Assert.Equal(new Npgsql.NpgsqlConnectionStringBuilder(connection).Database, db.Database.GetDbConnection().Database);
            var now = DateTimeOffset.UtcNow; var work = Guid.NewGuid(); var release = Guid.NewGuid();
            db.Works.Add(new() { Id = work, WorkspaceId = workspace, Slug = "services-" + work.ToString("N"), Title = "Test", Description = "Test",
                Audience = WorkAudience.Public, IsPublished = true, ActiveReleaseId = release, MetadataRevision = 1, CreatedAt = now, UpdatedAt = now });
            db.WorkReleases.Add(new() { Id = release, WorkId = work, Sha256 = new string('a', 64), StorageKey = "test", IsValidated = true,
                ArtifactJson = Ayrport.Application.Works.ArtifactOutput.DefaultManifest, CreatedAt = now, ValidatedAt = now });
            await db.SaveChangesAsync();
            return new(factory, accounts, work);
        }
        public async ValueTask DisposeAsync()
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AyrportDbContext>();
            await db.Works.Where(x => x.Id == Work).ExecuteDeleteAsync();
            await Factory.DisposeAsync();
        }
    }
}
