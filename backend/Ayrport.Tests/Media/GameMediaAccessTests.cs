using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Media;

public sealed class GameMediaAccessTests
{
    [Theory]
    [InlineData(GameAudience.Public, false, true)]
    [InlineData(GameAudience.Public, true, true)]
    [InlineData(GameAudience.Unlisted, false, false)]
    [InlineData(GameAudience.Unlisted, true, false)]
    public void Only_public_artwork_is_cached_publicly_also_before_a_purchase(GameAudience audience, bool unbought, bool cacheable)
    {
        var title = new GameDetails(new GameSnapshot(Guid.NewGuid(), "ws", audience, true, true, false), "title", "Title", "");
        var read = new GameReadResult(unbought ? null : title, unbought ? AccessDecision.NotFound : AccessDecision.Allowed,
            new PublishingEntitlement("ws", true, null, Permanent: true))
        {
            Maker = FakeMakers.Of("ws"), Unbought = unbought ? title : null
        };
        Assert.Equal(cacheable, GameMediaAccess.IsPublic(read, DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData(null, 300)]
    [InlineData(3600, 300)]
    [InlineData(42, 42)]
    [InlineData(-1, 0)]
    public void Public_images_are_cached_for_five_minutes_but_not_past_the_end_of_the_right(int? seconds, int expected)
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(expected, GameMediaAccess.PublicMaxAge(
            new PublishingEntitlement("ws", true, seconds is { } left ? now.AddSeconds(left) : null, Permanent: seconds is null), now));
    }
}
