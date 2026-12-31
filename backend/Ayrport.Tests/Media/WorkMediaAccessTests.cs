using Ayrport.Application.Access;
using Ayrport.Application.Media;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Media;

public sealed class WorkMediaAccessTests
{
    [Theory]
    [InlineData(WorkAudience.Public, false, true)]
    [InlineData(WorkAudience.Public, true, true)]
    [InlineData(WorkAudience.Unlisted, false, false)]
    [InlineData(WorkAudience.Unlisted, true, false)]
    public void Only_public_artwork_is_cached_publicly_also_before_a_purchase(WorkAudience audience, bool unbought, bool cacheable)
    {
        var title = new WorkDetails(new WorkSnapshot(Guid.NewGuid(), "ws", audience, true, true, false), "title", "Title", "",
            ContentRating.Unknown);
        var read = new WorkReadResult(unbought ? null : title, unbought ? AccessDecision.NotFound : AccessDecision.Allowed,
            new PublishingEntitlement("ws", true, null, Permanent: true))
        {
            Maker = FakeMakers.Of("ws"), Unbought = unbought ? title : null
        };
        Assert.Equal(cacheable, WorkMediaAccess.IsPublic(read, DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData(null, 300)]
    [InlineData(3600, 300)]
    [InlineData(42, 42)]
    [InlineData(-1, 0)]
    public void Public_images_are_cached_for_five_minutes_but_not_past_the_end_of_the_right(int? seconds, int expected)
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(expected, WorkMediaAccess.PublicMaxAge(
            new PublishingEntitlement("ws", true, seconds is { } left ? now.AddSeconds(left) : null, Permanent: seconds is null), now));
    }
}
