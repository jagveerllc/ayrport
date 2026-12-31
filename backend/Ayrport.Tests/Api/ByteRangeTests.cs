using Ayrport.Api.Delivery;

namespace Ayrport.Tests.Api;

public sealed class ByteRangeTests
{
    [Theory]
    [InlineData("bytes=0-0", 0, 0)]
    [InlineData("bytes=25-", 25, 99)]
    [InlineData("bytes=15-500", 15, 99)]
    [InlineData("bytes=-5", 95, 99)]
    [InlineData("bytes=-101", 0, 99)]
    public void Single_ranges_are_bounded(string request, long start, long end) =>
        Assert.Equal((start, end), ByteRange.Parse(request, 100));

    [Theory]
    [InlineData("bytes=100-")]
    [InlineData("bytes=12-9")]
    [InlineData("bytes=-0")]
    [InlineData("bytes=2-3,7-8")]
    [InlineData("frames=0-10")]
    [InlineData("bytes=18446744073709551616-")]
    public void Invalid_ranges_fail_closed(string request) =>
        Assert.Null(ByteRange.Parse(request, 100));
}
