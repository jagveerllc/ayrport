using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Jagveer.Platform.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Ayrport.Application.Common;
using Ayrport.Application.WorkServices;
using Ayrport.Api.WorkServices;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Access;

/// <summary>
/// A team work's members lose it the moment they stop being members: removed, gone by leaving, or the
/// team deleted in Accounts. From the next request on they can't read or start it, an open session's files and requests are refused,
/// and an open live connection ends at its next message. Their own saves stay listable and exportable.
/// </summary>
public sealed class TeamMembershipAccessPostgresTests
{
    [PostgresFact]
    public async Task Team_search_is_live_only_scoped_to_current_membership_and_private_to_the_player()
    {
        await using var fixture = await WorkFixture.CreateAsync();
        var member = fixture.Member;
        var path = $"/api/workspaces/{fixture.Team}/team-works";
        fixture.Accounts.Join(fixture.Team, WorkFixture.MemberSubject, WorkspaceRole.Viewer);
        var response = await member.GetAsync(path + "?q=TEAM&mobile=true");
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        var card = Assert.Single((await response.Content.ReadFromJsonAsync<ListPage<JsonElement>>())!.Items);
        Assert.Equal(fixture.Work, card.GetProperty("id").GetGuid());
        Assert.Equal("Team game", card.GetProperty("title").GetString());
        Assert.Empty((await member.GetFromJsonAsync<ListPage<JsonElement>>(path + "?q=draft"))!.Items);
        Assert.Empty((await member.GetFromJsonAsync<ListPage<JsonElement>>("/api/works?q=team"))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync("/api/workspaces/ws_other/team-works")).StatusCode);
        fixture.Accounts.Leave(fixture.Team, WorkFixture.MemberSubject);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync(path)).StatusCode);
    }

    [PostgresFact]
    public async Task A_removed_member_loses_play_saves_and_work_services_at_once()
    {
        await using var fixture = await WorkFixture.CreateAsync();
        var (owner, member, work) = (fixture.Owner, fixture.Member, fixture.Work);

        // While a member: the work, a launch and its files, a save, work services and a live connection.
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync($"/api/works/{work}")).StatusCode);
        var open = await LaunchedWork.StartAsync(member, work);
        var cookie = await open.OpenAsync(member);
        Assert.Equal(HttpStatusCode.OK, await open.StatusAsync(member, "index.html", cookie));
        await ServeAsync(member, work, "saves.save", Save);
        await ServeAsync(member, work, "person.get");
        var room = (await ServeAsync(owner, work, "rooms.create")).GetProperty("roomId").GetGuid();
        await ServeAsync(member, work, "rooms.join", new { roomId = room });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var ownerSocket = await fixture.ConnectAsync(fixture.OwnerHost, owner, room, deadline.Token);
        using var memberSocket = await fixture.ConnectAsync(fixture.MemberHost, member, room, deadline.Token);
        await SendEventAsync(ownerSocket, 1, deadline.Token);
        Assert.Contains("\"n\":1", await ReadAsync(memberSocket, deadline.Token));

        fixture.Accounts.Leave(fixture.Team, WorkFixture.MemberSubject);

        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/works/{work}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await open.StatusAsync(member, "index.html", cookie));
        Assert.Equal(HttpStatusCode.NotFound, (await LaunchedWork.AskAsync(member, work)).StatusCode);
        foreach (var (service, with) in new (string, object)[]
        {
            ("saves.load", new { slot = "main" }), ("saves.save", Save), ("person.get", new { }),
            ("rooms.read", new { roomId = room }), ("rooms.ticket", new { roomId = room })
        })
            await TeamPeople.AssertProblemAsync(await AskAsync(member, work, service, with), HttpStatusCode.NotFound, "unavailable");

        // A live socket is rechecked at most once per MembershipRecheck (each check is a call to
        // Accounts), so after that the next live event ends the removed member's connection instead of reaching
        // them.
        await Task.Delay(WorkRealtimeRelay.MembershipRecheck + TimeSpan.FromMilliseconds(500), deadline.Token);
        await SendEventAsync(ownerSocket, 2, deadline.Token);
        await AssertClosedAsync(memberSocket, deadline.Token);

        // Saves belong to the player: still listed and exportable, though the work can't be played.
        var saves = await member.GetFromJsonAsync<JsonElement[]>("/api/me/saves");
        Assert.Equal(work, Assert.Single(saves!).GetProperty("workId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/me/saves/export")).StatusCode);
        // The Owner still plays it.
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/works/{work}")).StatusCode);
        ownerSocket.Abort();
    }

    /// <summary>A browser can't send a token with a WebSocket, so to the server nobody is signed in there.</summary>
    [PostgresFact]
    public async Task Players_of_a_private_instance_meet_in_a_room()
    {
        await using var fixture = await WorkFixture.CreateAsync(publicAccess: false);
        var (owner, member, work) = (fixture.Owner, fixture.Member, fixture.Work);
        var nobody = fixture.Nobody();
        var room = (await ServeAsync(owner, work, "rooms.create")).GetProperty("roomId").GetGuid();
        await ServeAsync(member, work, "rooms.join", new { roomId = room });

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var ownerSocket = await fixture.ConnectAsync(nobody, owner, room, deadline.Token);
        using var memberSocket = await fixture.ConnectAsync(nobody, member, room, deadline.Token);
        await SendEventAsync(ownerSocket, 1, deadline.Token);
        Assert.Contains("\"n\":1", await ReadAsync(memberSocket, deadline.Token));

        // Only that route is open, and what isn't a socket learns nothing there.
        using var anonymous = nobody.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/api/works/{work}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AskAsync(anonymous, work, "rooms.ticket", new { roomId = room })).StatusCode);
        foreach (var id in new[] { work, Guid.NewGuid() })
            Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.GetAsync($"/api/works/{id}/rooms/{room}/socket")).StatusCode);
        ownerSocket.Abort();
        memberSocket.Abort();
    }

    [PostgresFact]
    public async Task A_Viewer_plays_and_a_deleted_team_ends_access_for_its_Owner()
    {
        await using var fixture = await WorkFixture.CreateAsync();
        var (owner, member, work) = (fixture.Owner, fixture.Member, fixture.Work);
        var open = await LaunchedWork.StartAsync(member, work);
        var cookie = await open.OpenAsync(member);
        Assert.Equal(HttpStatusCode.OK, await open.StatusAsync(member, "index.html", cookie));

        // A Viewer still plays a Team work.
        fixture.Accounts.Join(fixture.Team, WorkFixture.MemberSubject, WorkspaceRole.Viewer);
        Assert.Equal(HttpStatusCode.OK, await open.StatusAsync(member, "index.html", cookie));
        await ServeAsync(member, work, "person.get");

        fixture.Accounts.Leave(fixture.Team, WorkFixture.MemberSubject);
        Assert.Equal(HttpStatusCode.NotFound, await open.StatusAsync(member, "index.html", cookie));
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/api/works/{work}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(member, work, "person.get")).StatusCode);

        // Deleting the team takes the work from its Owner too, launches included.
        var owned = await LaunchedWork.StartAsync(owner, work);
        var ownerCookie = await owned.OpenAsync(owner);
        Assert.Equal(HttpStatusCode.OK, await owned.StatusAsync(owner, "index.html", ownerCookie));
        fixture.Accounts.Delete(fixture.Team);
        Assert.Equal(HttpStatusCode.NotFound, await owned.StatusAsync(owner, "index.html", ownerCookie));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/works/{work}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(owner, work, "person.get")).StatusCode);
    }

    private static readonly object Save = new { slot = "main", data = new { level = 1 }, revision = (long?)null };

    private static Task<HttpResponseMessage> AskAsync(HttpClient client, Guid work, string service, object? with = null) =>
        client.PostAsJsonAsync($"/api/works/{work}/services", new { service, with = with ?? new { } });

    /// <summary>What the service answered.</summary>
    private static async Task<JsonElement> ServeAsync(HttpClient client, Guid work, string service, object? with = null)
    {
        using var response = await AskAsync(client, work, service, with);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("result");
    }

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

    /// <summary>A work for a team that has an Owner and a Member, each on an API host of their own.</summary>
    private sealed class WorkFixture(WorkHosts hosts) : IAsyncDisposable
    {
        public const string OwnerSubject = "team-owner";
        public const string MemberSubject = "team-member";

        public required WebApplicationFactory<Program> OwnerHost { get; init; }
        public required WebApplicationFactory<Program> MemberHost { get; init; }
        public required string Team { get; init; }
        public required Guid Work { get; init; }
        public HttpClient Owner => field ??= OwnerHost.CreateClient(NoCookies);
        public HttpClient Member => field ??= MemberHost.CreateClient(NoCookies);
        public TestAccounts Accounts => hosts.Accounts;
        private static WebApplicationFactoryClientOptions NoCookies => new() { AllowAutoRedirect = false, HandleCookies = false };

        /// <summary>A host where every request is anonymous.</summary>
        public WebApplicationFactory<Program> Nobody() => hosts.People.Host(null!);

        public static async Task<WorkFixture> CreateAsync(bool publicAccess = true)
        {
            var hosts = await WorkHosts.CreateAsync(new() { ["Features:publicAccess"] = publicAccess ? "true" : "false" }, live: true);
            var team = hosts.Accounts.Team("team-game", OwnerSubject, (MemberSubject, WorkspaceRole.Member));
            hosts.Accounts.Publish(team);
            await using var db = hosts.Db();
            var work = await hosts.SeedAsync(db, team, [("index.html", "text/html", "<html>team game</html>")], says => says with
            {
                Title = "Team game", Display = new(Inputs: ["touch"]), Uses = [WorkServiceRequests.Rooms]
            }, WorkAudience.Team);
            // A version that isn't active yet has another title.
            db.WorkReleases.Add(TestVersions.Release(work, TestVersions.Says("Draft title", "2.0.0")));
            await db.SaveChangesAsync();
            return new WorkFixture(hosts)
            {
                OwnerHost = hosts.People.Host(OwnerSubject), MemberHost = hosts.People.Host(MemberSubject, "member@example.com"),
                Team = team, Work = work
            };
        }

        public async Task<WebSocket> ConnectAsync(WebApplicationFactory<Program> host, HttpClient client, Guid room,
            CancellationToken ct)
        {
            while (!host.Services.GetRequiredService<WorkRealtimeRelay>().Available)
                await Task.Delay(20, ct);
            var token = (await ServeAsync(client, Work, "rooms.ticket", new { roomId = room })).GetProperty("ticket").GetString()!;
            var socketClient = host.Server.CreateWebSocketClient();
            socketClient.ConfigureRequest = request => request.Headers["Origin"] = "https://app.example.test";
            var socket = await socketClient.ConnectAsync(new Uri($"ws://localhost/api/works/{Work}/rooms/{room}/socket"), ct);
            await socket.SendAsync(Encoding.UTF8.GetBytes(token), WebSocketMessageType.Text, true, ct);
            Assert.Contains("connected", await ReadAsync(socket, ct));
            return socket;
        }

        public ValueTask DisposeAsync() => hosts.DisposeAsync();
    }
}
