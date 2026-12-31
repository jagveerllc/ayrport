using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Publishing;

public sealed class CommercialTypeTests
{
    [Theory]
    [InlineData("play", "game,puzzle", "game")]
    [InlineData("read", "poem", "poem")]
    [InlineData("read", "story,lesson", "story")]
    [InlineData("listen", "music", "track")]
    [InlineData("explore", "audio,music", "track")]
    [InlineData(null, "audio", "track")]
    [InlineData("view", "picture,comic", "image")]
    [InlineData("watch", "game", null)]
    [InlineData("explore", "music,film", null)]
    [InlineData("explore", "poem,picture", null)]
    [InlineData("read", "poem,story", null)]
    [InlineData("play", "music", null)]
    [InlineData("play", "unknown", null)]
    [InlineData("explore", "", null)]
    public void A_proposal_needs_one_supported_type_and_a_consistent_action(string? action, string categories, string? expected) =>
        Assert.Equal(expected, TypeOf(action, categories.Split(',', StringSplitOptions.RemoveEmptyEntries)));

    private static string? TypeOf(string? action, string[] categories) =>
        (TestVersions.Says() with { Action = action, Categories = categories }).CommercialType();
}
