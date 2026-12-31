using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Ayrport.Api.WorkServices;
using Ayrport.Application.WorkServices;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.WorkServices;

/// <summary>Hosts that carry the live events of rooms, a replica for each person, and the sockets that the app opens there.</summary>
internal static class LiveRooms
{
    private const string App = "http://localhost";

    /// <param name="services">Changes what every replica runs with.</param>
    public static Task<TeamPeople> StartAsync(Action<IServiceCollection>? services = null) =>
        TeamPeople.CreateAsync((connection, subject, claims) => new AyrportApiFactory(new()
        {
            ["ConnectionStrings:Database"] = connection, ["WorkDelivery:RootDomain"] = "games.localhost",
            ["WorkDelivery:Enabled"] = "true", ["WorkDelivery:Scheme"] = "http", ["WorkDelivery:AppOrigin"] = App
        }, configure: builder => builder.UseTestSubject(subject, claims).ConfigureTestServices(all =>
        {
            all.AddHostedService(provider => provider.GetRequiredService<WorkRealtimeRelay>());
            services?.Invoke(all);
        })));

    /// <summary>A title of the team "makers", whose owner is "maker", that says it has rooms.</summary>
    public static async Task<Guid> SeedAsync(TeamPeople people, WorkAudience audience = WorkAudience.Public)
    {
        var team = people.Accounts.Team("makers", "maker");
        people.Accounts.Publish(team);
        await using var db = people.Db();
        return await PlayableWorks.SeedAsync(db, team, audience, change: says => says with { Uses = [WorkServiceRequests.Rooms] });
    }

    /// <summary>The app's socket for a room, which sends its ticket first.</summary>
    public static async Task<WebSocket> OpenAsync(this WebApplicationFactory<Program> host, Guid work, Guid room, string ticket,
        CancellationToken ct)
    {
        while (!host.Services.GetRequiredService<WorkRealtimeRelay>().Available) await Task.Delay(20, ct);
        var client = host.Server.CreateWebSocketClient();
        client.ConfigureRequest = request => request.Headers.Origin = App;
        var socket = await client.ConnectAsync(new Uri($"ws://localhost/api/works/{work}/rooms/{room}/socket"), ct);
        await socket.SayAsync(ticket, ct);
        return socket;
    }

    public static async Task<string> TicketAsync(this HttpClient client, Guid work, Guid room) =>
        (await client.AskAsync(work, "rooms.ticket", new { roomId = room })).GetProperty("ticket").GetString()!;

    public static Task SayAsync(this WebSocket socket, string text, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);

    /// <summary>The next message as text. It fails once the socket ended.</summary>
    public static async Task<string> HearAsync(this WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[4096];
        var read = await socket.ReceiveAsync(buffer, ct);
        if (read.MessageType == WebSocketMessageType.Close) throw new WebSocketException("closed");
        return Encoding.UTF8.GetString(buffer, 0, read.Count);
    }

    public static async Task<JsonElement> HearJsonAsync(this WebSocket socket, CancellationToken ct) =>
        JsonElement.Parse(await socket.HearAsync(ct));
}
