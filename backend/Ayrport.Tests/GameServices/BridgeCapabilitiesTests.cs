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
        // Studio previews have one in-memory bookmark, separate from a player's slots.
        var previewStart = bridge.IndexOf("private storyPreview(", StringComparison.Ordinal);
        Assert.True(previewStart >= 0);
        var previewEnd = bridge.IndexOf("\n  }", previewStart, StringComparison.Ordinal);
        Assert.True(previewEnd > previewStart);
        var preview = bridge[previewStart..previewEnd];
        Assert.Contains("maxSlots: 1,", preview);
        Assert.Contains("canSave: false", preview);
        Assert.Equal(1, Count(preview, "maxSlots: "));
        var hosted = bridge.Remove(previewStart, preview.Length);
        Assert.Contains($"maxSlots: {SaveSlots.MaxSlots},", hosted);
        Assert.Equal(1, Count(hosted, "maxSlots: "));
        foreach (var (key, value) in new[]
                 {
                     ("maxPlayers", GameRooms.MaxPlayers), ("messageBytes", GameRooms.MaxMessageBytes),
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
