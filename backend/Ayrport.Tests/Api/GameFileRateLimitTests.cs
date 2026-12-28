using System.Diagnostics;
using System.Net;
using Ayrport.Api.Startup;
using Ayrport.Application.Publishing;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Api;

/// <summary>
/// Every game file request (GET or HEAD) rechecks access, which is a control-plane call with a control plane. A
/// launch's requests are limited on its own origin, so one session looping HEAD requests can't make unbounded calls,
/// and its player's across all their launches (<see cref="SubjectRateLimitPostgresTests"/>), so launching again and
/// again doesn't bring fresh allowances.
/// </summary>
public sealed class GameFileRateLimitTests
{
    // Development's game root.
    private static string Host(Guid launch) => $"g-l{launch:N}.games.ayrport.localhost";

    [Fact]
    public async Task A_launch_gets_a_burst_of_every_file_of_the_largest_package_then_429()
    {
        await using var factory = new AyrportApiFactory();
        var client = factory.CreateClient();
        var launch = Guid.NewGuid();
        var clock = Stopwatch.StartNew();
        var allowed = 0;
        HttpStatusCode last = default;
        // The bucket refills 10 a second while this runs, so allow for that before expecting the first 429.
        while (allowed < RateLimits.GameFileBurst + 10 * (clock.Elapsed.TotalSeconds + 2))
        {
            last = (await Send(client, allowed % 2 == 0 ? HttpMethod.Head : HttpMethod.Get, launch)).StatusCode;
            if (last == HttpStatusCode.TooManyRequests) break;
            Assert.Equal(HttpStatusCode.NotFound, last); // no session cookie: past the limiter, refused as usual
            allowed++;
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        Assert.True(allowed >= RateLimits.GameFileBurst, $"only {allowed} requests before 429");
        // Another launch, on its own origin, has its own allowance.
        Assert.Equal(HttpStatusCode.NotFound, (await Send(client, HttpMethod.Head, Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public void A_caller_gets_five_launches_of_the_largest_package_at_once_then_fifty_a_second()
    {
        Assert.Equal((10_000, 50), (SubjectRateLimits.FileBurst, SubjectRateLimits.FilesPerSecond));
        using var limits = new SubjectRateLimits();
        var clock = Stopwatch.StartNew();
        var allowed = 0;
        while (limits.TryRequestFile("sub:ada") && allowed < 2 * SubjectRateLimits.FileBurst)
            allowed++;

        Assert.InRange(allowed, SubjectRateLimits.FileBurst,
            SubjectRateLimits.FileBurst + SubjectRateLimits.FilesPerSecond * (int)(clock.Elapsed.TotalSeconds + 1));
        // Someone else, or an anonymous address, has their own.
        Assert.True(limits.TryRequestFile("sub:grace"));
        Assert.True(limits.TryRequestFile("ip:203.0.113.9"));
    }

    [Fact]
    public void A_visitor_gets_a_twentieth_of_a_workspaces_monthly_downloads_at_once()
    {
        const long mib = 1024 * 1024;
        using var limits = new SubjectRateLimits();
        // Free's 5 GiB: 512 MiB, then nothing, and only of this workspace.
        for (var i = 0; i < 512; i++)
        {
            Assert.Equal(512 - i >= 32, limits.HasShareLeft("ip:203.0.113.9", "ws_free", 5120));
            Assert.True(limits.TryDownload("ip:203.0.113.9", "ws_free", 5120, mib));
        }
        Assert.False(limits.TryDownload("ip:203.0.113.9", "ws_free", 5120, mib));
        Assert.True(limits.TryDownload("ip:203.0.113.9", "ws_other", 5120, mib));
        Assert.True(limits.TryDownload("ip:203.0.113.10", "ws_free", 5120, mib));
        Assert.True(limits.TryDownload("sub:ada", "ws_free", 5120, mib));
        // The largest package can be opened once, but a visitor never gets more than a quarter of a small plan.
        Assert.True(limits.TryDownload("sub:ada", "ws_own", 2048, GamePackageInspector.MaxExpandedBytes));
        Assert.True(limits.TryDownload("sub:ada", "ws_small", 1000, 249 * mib));
        Assert.False(limits.TryDownload("sub:ada", "ws_small", 1000, 2 * mib));
        Assert.True(limits.TryDownload("sub:ada", "ws_large", 102_400, 5_119 * mib));
        Assert.False(limits.TryDownload("sub:ada", "ws_large", 102_400, 2 * mib));
        // Four replicas, each with what it gives at once and in a month, leave a fifth of Free's month to everybody else.
        var share = SubjectRateLimits.VisitorShare(5120);
        Assert.InRange(4L * (share.TokenLimit + 24 * 30 * share.TokensPerPeriod), 1, 1024 * 5120 * 4 / 5);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(5120)]
    [InlineData(102_400)]
    [InlineData(int.MaxValue)]
    public void A_visitor_never_gets_a_workspaces_whole_month(int limitMb)
    {
        var share = SubjectRateLimits.VisitorShare(limitMb);
        var month = 1024L * Math.Min(limitMb, 1024 * 1024);
        var most = share.TokenLimit + 31L * (TimeSpan.FromDays(1) / share.ReplenishmentPeriod) * share.TokensPerPeriod;
        // From one replica. In Free the largest package decides, and in a smaller plan the share itself is up to a quarter.
        Assert.InRange(most, 0.15 * month, limitMb switch { < 5120 => 0.99, 5120 => 0.21, _ => 0.16 } * month);
    }

    [Fact]
    public void A_visitor_loads_four_gibibytes_of_pictures_at_once()
    {
        const long largest = 4 * 1024 * 1024;
        using var limits = new SubjectRateLimits();
        for (var i = 0; i < 1024; i++) Assert.True(limits.TryLoadPicture("ip:203.0.113.9", largest));
        Assert.False(limits.TryLoadPicture("ip:203.0.113.9", largest));
        Assert.True(limits.TryLoadPicture("ip:203.0.113.10", largest));
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, Guid launch)
    {
        var request = new HttpRequestMessage(method, "/index.html");
        request.Headers.Host = Host(launch);
        return client.SendAsync(request);
    }
}
