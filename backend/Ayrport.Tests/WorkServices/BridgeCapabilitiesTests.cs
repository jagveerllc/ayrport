using Ayrport.Application.WorkServices;

namespace Ayrport.Tests.WorkServices;

/// <summary>
/// The web app checks a room's live events before it sends them, so its limits are copies of the server's: they must match.
/// </summary>
public sealed class BridgeCapabilitiesTests
{
    [Fact]
    public void The_rooms_have_the_servers_limits()
    {
        var rooms = File.ReadAllText(Path.Combine(Repository.Root, "spa", "ayrport", "src", "app", "core", "work",
            "rooms.ts"));
        foreach (var (key, value) in new[]
                 {
                     ("maxPlayers", WorkRooms.MaxPlayers),
                     ("messageBytes", WorkRooms.MaxMessageBytes),
                     ("eventsPerSecond", WorkRooms.MaxEventsPerSecond)
                 })
        {
            Assert.Equal(1, Count(rooms, $"{key}: "));
            Assert.Equal(1, Count(rooms, $"{key}: {value},"));
        }
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        for (var at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
