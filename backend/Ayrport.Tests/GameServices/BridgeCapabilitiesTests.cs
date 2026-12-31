using Ayrport.Application.GameServices;
using Ayrport.Application.Players;

namespace Ayrport.Tests.GameServices;

/// <summary>
/// The player's bridge answers <c>capabilities</c> itself, so its limits are copies of the server's: they must match.
/// </summary>
public sealed class BridgeCapabilitiesTests
{
    [Fact]
    public void The_bridge_reports_the_servers_limits()
    {
        var bridge = File.ReadAllText(Path.Combine(Repository.Root, "spa", "ayrport", "src", "app", "core",
            "player-bridge.ts"));
        foreach (var (key, value) in new[]
                 {
                     ("maxSlots", SaveSlots.MaxSlots),
                     ("maxPlayers", GameRooms.MaxPlayers),
                     ("messageBytes", GameRooms.MaxMessageBytes),
                     ("eventsPerSecond", GameRooms.MaxEventsPerSecond)
                 })
        {
            Assert.Equal(1, Count(bridge, $"{key}: "));
            Assert.Equal(1, Count(bridge, $"{key}: {value},"));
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
