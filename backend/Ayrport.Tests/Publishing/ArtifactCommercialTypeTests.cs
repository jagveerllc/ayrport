using System.Text.Json;
using Ayrport.Application.Publishing;

namespace Ayrport.Tests.Publishing;

public sealed class ArtifactCommercialTypeTests
{
    [Theory]
    [InlineData("play", "game,puzzle", "game")]
    [InlineData("read", "poetry", "poem")]
    [InlineData("read", "stories,fiction", "story")]
    [InlineData("listen", "song", "track")]
    [InlineData("explore", "audio", "track")]
    [InlineData("view", "illustration,gallery", "image")]
    [InlineData("watch", "game", null)]
    [InlineData("explore", "music,film", null)]
    [InlineData("explore", "poem,illustration", null)]
    [InlineData("read", "poem,story", null)]
    [InlineData("play", "track", null)]
    [InlineData("play", "unknown", null)]
    [InlineData("explore", "", null)]
    public void A_proposal_needs_one_supported_type_and_a_consistent_action(
        string action, string categories, string? expected)
    {
        var profile = new ArtifactProfile(action, categories.Split(',', StringSplitOptions.RemoveEmptyEntries), [], [], []);
        Assert.Equal(expected, profile.ProposedType());
    }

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
        using var manifest = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(Repository.Root, "examples", example, WorkPackageManifest.FileName)));
        var profile = new ArtifactProfile(manifest.RootElement.GetProperty("action").GetString()!,
            [.. manifest.RootElement.GetProperty("categories").EnumerateArray().Select(category => category.GetString()!)], [], [], []);
        Assert.Equal(expected, profile.ProposedType());
    }
}
