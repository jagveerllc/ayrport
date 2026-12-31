using System.Text.Json;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Publishing;

public sealed class CommercialTypeTests
{
    [Theory]
    [InlineData("play", "game,puzzle", "game")]
    [InlineData("read", "poetry", "poem")]
    [InlineData("read", "stories,fiction", "story")]
    [InlineData("listen", "song", "track")]
    [InlineData("explore", "audio", "track")]
    [InlineData(null, "audio", "track")]
    [InlineData("view", "illustration,gallery", "image")]
    [InlineData("watch", "game", null)]
    [InlineData("explore", "music,film", null)]
    [InlineData("explore", "poem,illustration", null)]
    [InlineData("read", "poem,story", null)]
    [InlineData("play", "track", null)]
    [InlineData("play", "unknown", null)]
    [InlineData("explore", "", null)]
    public void A_proposal_needs_one_supported_type_and_a_consistent_action(string? action, string categories, string? expected) =>
        Assert.Equal(expected, TypeOf(action, categories.Split(',', StringSplitOptions.RemoveEmptyEntries)));

    /// <summary>People start from these: what they make can be sold, except a film, which has no type.</summary>
    [Theory]
    [InlineData("artifacts/paper-lighthouse", "story")]
    [InlineData("artifacts/the-last-ferry", "story")]
    [InlineData("artifacts/tide-lines", "poem")]
    [InlineData("artifacts/pulse-garden", "track")]
    [InlineData("artifacts/coast-gallery", "image")]
    [InlineData("artifacts/orbit-studio", null)]
    [InlineData("web-starters/tidal-light", "image")]
    [InlineData("godot-starters/platformer-2d", "game")]
    [InlineData("godot-starters/adventure-3d", "game")]
    [InlineData("web-game", "game")]
    public void An_example_names_one_type(string example, string? expected)
    {
        using var says = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(Repository.Root, "examples", example, "ayrport-game.json")));
        Assert.Equal(expected, TypeOf(says.RootElement.GetProperty("action").GetString(),
            [.. says.RootElement.GetProperty("categories").EnumerateArray().Select(category => category.GetString()!)]));
    }

    private static string? TypeOf(string? action, string[] categories) =>
        (TestVersions.Says() with { Action = action, Categories = categories }).CommercialType();
}
