using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jagveer.Platform.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ayrport.Application.Common;
using Ayrport.Api.GameServices;
using Ayrport.Domain.Access;
using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Access;

/// <summary>
/// A team game's members lose it the moment they stop being members: removed, gone by leaving, or the
/// team deleted in Accounts. From the next request on they can't read or launch it, an open launch's files are refused, saves
/// through the game and game services are refused, and an open live connection ends at its next message. Their own
/// saves stay listable and exportable.
/// </summary>
public sealed class TeamMembershipAccessPostgresTests
{
    private const string GameFile = "<html><body>team game</body></html>";

    [PostgresFact]
    public async Task Team_search_is_live_only_scoped_to_current_membership_and_private_to_the_player()
    {
        await using var fixture = await GameFixture.CreateAsync();
        var member = fixture.Member;
        var path = $"/api/workspaces/{fixture.Team}/team-works";
        fixture.Accounts.Join(fixture.Team, GameFixture.MemberSubject, WorkspaceRole.Viewer);
        var response = await member.GetAsync(path + "?q=TEAM&mobile=true");
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        var card = Assert.Single((await response.Content.ReadFromJsonAsync<ListPage<JsonElement>>())!.Items);
        Assert.Equal(fixture.Game, card.GetProperty("id").GetGuid());
        Assert.Equal("Team game", card.GetProperty("title").GetString());
        Assert.Empty((await member.GetFromJsonAsync<ListPage<JsonElement>>(path + "?q=draft"))!.Items);
        Assert.Empty((await member.GetFromJsonAsync<ListPage<JsonElement>>("/api/games?q=team"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync("/api/workspaces/ws_other/team-works")).StatusCode);
        fixture.Accounts.Leave(fixture.Team, GameFixture.MemberSubject);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync(path)).StatusCode);
    }

    [PostgresFact]
    public async Task A_removed_member_loses_play_saves_and_game_services_at_once()
    {
        await using var fixture = await GameFixture.CreateAsync();
        var (owner, member, game) = (fixture.Owner, fixture.Member, fixture.Game);

        // While a member: the game, a launch and its files, a save, game services and a live connection.
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync($"/api/games/{game}")).StatusCode);
        var (host, cookie) = await LaunchAsync(member, game);
        Assert.Equal(HttpStatusCode.OK, (await GameFileAsync(member, host, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(member, game)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ServiceAsync(member, game, "getPlayer", new { })).StatusCode);
        var room = (await (await ServiceAsync(owner, game, "createRoom", new { })).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("roomId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await ServiceAsync(member, game, "joinRoom", new { roomId = room })).StatusCode);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var ownerSocket = await fixture.ConnectAsync(fixture.OwnerHost, owner, room, deadline.Token);
        using var memberSocket = await fixture.ConnectAsync(fixture.MemberHost, member, room, deadline.Token);
        await SendEventAsync(ownerSocket, 1, deadline.Token);
        Assert.Contains("\"n\":1", await ReadAsync(memberSocket, deadline.Token));

        fixture.Accounts.Leave(fixture.Team, GameFixture.MemberSubject);

        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/games/{game}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GameFileAsync(member, host, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.PostAsync($"/api/games/{game}/launch", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/games/{game}/saves/main")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SaveAsync(member, game)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ServiceAsync(member, game, "getPlayer", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ServiceAsync(member, game, "readRoom", new { roomId = room })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ServiceAsync(member, game, "socketTicket", new { roomId = room })).StatusCode);

        // A live socket is rechecked at most once per MembershipRecheck (each check is a call to
        // Accounts), so after that the next live event ends the removed member's connection instead of reaching
        // them.
        await Task.Delay(GameRealtimeRelay.MembershipRecheck + TimeSpan.FromMilliseconds(500), deadline.Token);
        await SendEventAsync(ownerSocket, 2, deadline.Token);
        await AssertClosedAsync(memberSocket, deadline.Token);

        // Saves belong to the player: still listed and exportable, though the game can't be played.
        var saves = await member.GetFromJsonAsync<JsonElement[]>("/api/me/saves");
        Assert.Equal(game, Assert.Single(saves!).GetProperty("gameId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/me/saves/export")).StatusCode);
        // The Owner still plays it.
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/games/{game}")).StatusCode);
        ownerSocket.Abort();
    }

    /// <summary>A browser can't send a token with a WebSocket, so to the server nobody is signed in there.</summary>
    [PostgresFact]
    public async Task Players_of_a_private_instance_meet_in_a_room()
    {
        await using var fixture = await GameFixture.CreateAsync(publicAccess: false);
        var (owner, member, game) = (fixture.Owner, fixture.Member, fixture.Game);
        var nobody = fixture.Nobody();
        var room = (await (await ServiceAsync(owner, game, "createRoom", new { })).Content
            .ReadFromJsonAsync<JsonElement>()).GetProperty("roomId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await ServiceAsync(member, game, "joinRoom", new { roomId = room })).StatusCode);

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var ownerSocket = await fixture.ConnectAsync(nobody, owner, room, deadline.Token);
        using var memberSocket = await fixture.ConnectAsync(nobody, member, room, deadline.Token);
        await SendEventAsync(ownerSocket, 1, deadline.Token);
        Assert.Contains("\"n\":1", await ReadAsync(memberSocket, deadline.Token));

        // Only that route is open, and what isn't a socket learns nothing there.
        using var anonymous = nobody.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/api/games/{game}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ServiceAsync(anonymous, game, "socketTicket", new { roomId = room })).StatusCode);
        foreach (var id in new[] { game, Guid.NewGuid() })
            Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.GetAsync($"/api/games/{id}/rooms/{room}/socket")).StatusCode);
        ownerSocket.Abort();
        memberSocket.Abort();
    }

    [PostgresFact]
    public async Task A_Viewer_plays_and_a_deleted_team_ends_access_for_its_Owner()
    {
        await using var fixture = await GameFixture.CreateAsync();
        var (owner, member, game) = (fixture.Owner, fixture.Member, fixture.Game);
        var (host, cookie) = await LaunchAsync(member, game);
        Assert.Equal(HttpStatusCode.OK, (await GameFileAsync(member, host, cookie)).StatusCode);

        // A Viewer still plays a Team game.
        fixture.Accounts.Join(fixture.Team, GameFixture.MemberSubject, WorkspaceRole.Viewer);
        Assert.Equal(HttpStatusCode.OK, (await GameFileAsync(member, host, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ServiceAsync(member, game, "getPlayer", new { })).StatusCode);

        fixture.Accounts.Leave(fixture.Team, GameFixture.MemberSubject);
        Assert.Equal(HttpStatusCode.NotFound, (await GameFileAsync(member, host, cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/games/{game}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ServiceAsync(member, game, "getPlayer", new { })).StatusCode);

        // Deleting the team takes the game from its Owner too, launches included.
        var (ownerHost, ownerCookie) = await LaunchAsync(owner, game);
        Assert.Equal(HttpStatusCode.OK, (await GameFileAsync(owner, ownerHost, ownerCookie)).StatusCode);
        fixture.Accounts.Delete(fixture.Team);
        Assert.Equal(HttpStatusCode.NotFound, (await GameFileAsync(owner, ownerHost, ownerCookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/games/{game}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ServiceAsync(owner, game, "getPlayer", new { })).StatusCode);
    }

    private static async Task<(string Host, string Cookie)> LaunchAsync(HttpClient client, Guid game)
    {
        var launch = await client.PostAsync($"/api/games/{game}/launch", null);
        Assert.True(launch.StatusCode == HttpStatusCode.OK, await launch.Content.ReadAsStringAsync());
        var embed = (await launch.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("embedUrl").GetString()!;
        var host = new Uri(embed).Host;
        var redeem = new HttpRequestMessage(HttpMethod.Post, "/__session")
        {
            Content = JsonContent.Create(new { ticket = embed.Split("#ticket=", 2)[1] })
        };
        redeem.Headers.Host = host;
        var redeemed = await client.SendAsync(redeem);
        Assert.Equal(HttpStatusCode.NoContent, redeemed.StatusCode);
        return (host, redeemed.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
    }

    private static Task<HttpResponseMessage> GameFileAsync(HttpClient client, string host, string cookie)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/index.html");
        request.Headers.Host = host;
        request.Headers.TryAddWithoutValidation("Cookie", cookie);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, Guid game)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/games/{game}/saves/main")
        {
            Content = JsonContent.Create(new { data = new { level = 1 } })
        };
        request.Headers.TryAddWithoutValidation("If-None-Match", "*");
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> ServiceAsync(HttpClient client, Guid game, string method, object payload) =>
        client.PostAsJsonAsync($"/api/games/{game}/services", new { method, payload });

    private static Task SendEventAsync(WebSocket socket, int n, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes($"{{\"type\":\"event\",\"data\":{{\"n\":{n}}}}}"),
            WebSocketMessageType.Text, true, ct);

    private static async Task<string> ReadAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[4096];
        var read = await socket.ReceiveAsync(buffer, ct);
        return Encoding.UTF8.GetString(buffer, 0, read.Count);
    }

    /// <summary>The socket ends without delivering anything further.</summary>
    private static async Task AssertClosedAsync(WebSocket socket, CancellationToken ct)
    {
        try
        {
            var buffer = new byte[4096];
            var read = await socket.ReceiveAsync(buffer, ct);
            Assert.Equal(WebSocketMessageType.Close, read.MessageType);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Aborted by the server: closed without a message. (Reaching the deadline instead fails the test.)
        }
    }

    /// <summary>
    /// A Team-audience game in a team with an Owner and a Member, each on their own API host
    /// with game delivery, local storage and the realtime relay.
    /// </summary>
    private sealed class GameFixture : IAsyncDisposable
    {
        public const string OwnerSubject = "team-owner";
        public const string MemberSubject = "team-member";

        private TeamPeople people = null!;
        private string scratch = null!;
        public WebApplicationFactory<Program> OwnerHost { get; private set; } = null!;
        public WebApplicationFactory<Program> MemberHost { get; private set; } = null!;
        public HttpClient Owner { get; private set; } = null!;
        public HttpClient Member { get; private set; } = null!;
        public TestAccounts Accounts => people.Accounts;
        public string Team { get; private set; } = null!;
        public Guid Game { get; } = Guid.NewGuid();

        /// <summary>A host where every request is anonymous.</summary>
        public WebApplicationFactory<Program> Nobody() => people.Host(null!);

        public static async Task<GameFixture> CreateAsync(bool publicAccess = true)
        {
            var scratch = Path.Combine(Path.GetTempPath(), "ayrport-team-access-" + Guid.NewGuid().ToString("N"));
            TeamPeople? people = null;
            people = await TeamPeople.CreateAsync((connection, subject, claims) =>
                new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Development");
                    builder.UseTestAccounts(people!.Accounts);
                    builder.UseTestSubject(subject, claims);
                    builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["ConnectionStrings:Database"] = connection, ["Database:Migrate"] = "skip",
                            ["Storage:Mode"] = "local", ["Storage:Root"] = scratch,
                            ["Processing:Mode"] = "disabled", ["Features:publicAccess"] = publicAccess ? "true" : "false",
                            ["GameDelivery:RootDomain"] = "games.localhost", ["GameDelivery:Enabled"] = "true",
                            ["GameDelivery:Scheme"] = "http", ["GameDelivery:Port"] = "80",
                            ["GameDelivery:AppOrigin"] = "http://localhost"
                        }));
                    builder.ConfigureServices(services => services.AddSingleton<Ayrport.Api.Storage.StoragePaths>());
                }));
            var fixture = new GameFixture { people = people, scratch = scratch };
            await fixture.SetUpAsync();
            return fixture;
        }

        private async Task SetUpAsync()
        {
            OwnerHost = people.Host(OwnerSubject);
            MemberHost = people.Host(MemberSubject, "member@example.com");
            var options = new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false };
            Owner = OwnerHost.CreateClient(options);
            Member = MemberHost.CreateClient(options);
            Team = Accounts.Team("team-game", OwnerSubject, (MemberSubject, WorkspaceRole.Member));
            Accounts.Publish(Team);

            var release = Guid.NewGuid();
            var releaseDir = Path.Combine(scratch, "releases", release.ToString("N"));
            Directory.CreateDirectory(releaseDir);
            await File.WriteAllTextAsync(Path.Combine(releaseDir, "index.html"), GameFile);
            var now = DateTimeOffset.UtcNow;
            await using var db = people.Db();
            var game = new GameRecord
            {
                Id = Game, WorkspaceId = Team, Slug = "team-game-" + Game.ToString("N"), Title = "Team game",
                MobileFriendly = true, Description = "", Audience = GameAudience.Team, IsPublished = true,
                ActiveReleaseId = release, CreatedAt = now, UpdatedAt = now
            };
            game.GoLive();
            game.Title = "Draft title";
            db.Games.Add(game);
            db.GameReleases.Add(new GameReleaseRecord
            {
                Id = release, GameId = Game, Sha256 = new string('b', 64), StorageKey = "releases/" + release.ToString("N"),
                IsValidated = true, CreatedAt = now, ValidatedAt = now,
                ArtifactJson = Ayrport.Application.Works.ArtifactOutput.DefaultManifest
            });
            db.ReleaseFiles.Add(new ReleaseFileRecord
            {
                ReleaseId = release, Path = "index.html", Bytes = Encoding.UTF8.GetByteCount(GameFile),
                Sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(GameFile)))
            });
            await db.SaveChangesAsync();
        }

        public async Task<WebSocket> ConnectAsync(WebApplicationFactory<Program> host, HttpClient client, Guid room,
            CancellationToken ct)
        {
            while (!host.Services.GetRequiredService<GameRealtimeRelay>().Available)
                await Task.Delay(20, ct);
            var ticket = await ServiceAsync(client, Game, "socketTicket", new { roomId = room });
            Assert.True(ticket.IsSuccessStatusCode, await ticket.Content.ReadAsStringAsync());
            var token = (await ticket.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticket").GetString()!;
            var socketClient = host.Server.CreateWebSocketClient();
            socketClient.ConfigureRequest = request => request.Headers["Origin"] = "http://localhost";
            var socket = await socketClient.ConnectAsync(new Uri($"ws://localhost/api/games/{Game}/rooms/{room}/socket"), ct);
            await socket.SendAsync(Encoding.UTF8.GetBytes(token), WebSocketMessageType.Text, true, ct);
            Assert.Contains("connected", await ReadAsync(socket, ct));
            return socket;
        }

        public async ValueTask DisposeAsync()
        {
            await people.DisposeAsync();
            if (Directory.Exists(scratch))
                Directory.Delete(scratch, recursive: true);
        }
    }
}
