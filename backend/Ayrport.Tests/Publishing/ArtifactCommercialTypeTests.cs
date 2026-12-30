using Ayrport.Application.Publishing;
using Ayrport.Infrastructure.Database;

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
        Assert.Equal(expected, TitleBindings.ProposedType(profile));
    }
}
