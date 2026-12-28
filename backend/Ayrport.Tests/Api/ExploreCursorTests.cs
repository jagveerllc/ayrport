using System.Net;
using System.Net.Http.Json;
using Jagveer.Platform.Contracts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Ayrport.Application.Common;
using Ayrport.Application.Access;
using Ayrport.Application.Gamelets;
using Ayrport.Tests.Retention;
using Ayrport.Tests.TestSupport;

namespace Ayrport.Tests.Api;

public sealed class ExploreCursorTests
{
    private sealed class Offline : IExploreSelector, IWorkspaceDeliveryUsage
    {
        public List<(string Kinds, long Turn)> Queries { get; } = [];
        public List<long> Seeds { get; } = [];

        public Task<IReadOnlyList<ExploreCandidate>> SelectAsync(FeedSelection feed, ShuffleCursor cursor, int take,
            CancellationToken ct)
        {
            Queries.Add((string.Join(',', feed.Kinds), cursor.Turn));
            Seeds.Add(cursor.Seed);
            var count = (int)Math.Min(take, 257 - cursor.Turn);
            return Task.FromResult<IReadOnlyList<ExploreCandidate>>(Enumerable.Range(1, count).Select(offset =>
                new ExploreCandidate(Guid.NewGuid(), "offline", "game", "Title", "slug", Guid.NewGuid(), Guid.NewGuid(),
                    "sample", "Sample", "", 15, null, null, cursor.Turn + offset, 1)).ToArray());
        }

        public Task<IReadOnlyDictionary<string, long>> GetManyAsync(IReadOnlyCollection<string> workspaceIds,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>());
    }

    [Fact]
    public async Task Empty_pages_advance_past_unavailable_publishers()
    {
        var offline = new Offline();
        await using var api = new AyrportApiFactory(new()
        {
            ["Stories:Reading"] = "true", ["Stories:Discovery"] = "true", ["Stories:Excerpts"] = "true"
        }, configure: web => web.ConfigureTestServices(services =>
        {
            services.AddSingleton<IExploreSelector>(offline);
            services.AddSingleton<IWorkspaceDeliveryUsage>(offline);
            services.AddSingleton<IWorkspaceEntitlements>(new FakeEntitlements());
            services.AddSingleton<IMakers>(new FakeMakers());
        }));
        using var client = api.CreateClient();
        var first = (await client.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore"))!;
        Assert.Empty(first.Items);
        Assert.NotNull(first.NextCursor);
        Assert.Equal([("game,story", 0), ("game,story", 64), ("game,story", 128), ("game,story", 192)], offline.Queries);
        // The same shuffle goes on when the person changes what the feed shows.
        var last = (await client.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?kinds=story&cursor=" + first.NextCursor))!;
        Assert.Empty(last.Items);
        Assert.Null(last.NextCursor);
        Assert.Equal(("story", 256), offline.Queries[^1]);
        Assert.Single(offline.Seeds.Distinct());
        // This instance has no music, so asking for it finds nothing.
        Assert.Empty((await client.GetFromJsonAsync<ListPage<ExploreCard>>("/api/explore?kinds=track"))!.Items);
        Assert.Equal(5, offline.Queries.Count);
        foreach (var query in new[] { "kinds=unknown", "kinds=", "kinds=game,", "limit=0", "limit=21", "cursor=" + first.NextCursor[..32],
            "cursor=" + ShuffleCursor.Start(1, DateTimeOffset.MinValue.AddDays(6)).Encode(), "sort=newest", "sort=", "hide=liked", "hide=seen," })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/explore?" + query)).StatusCode);
    }

    [Fact]
    public async Task Each_day_has_a_shuffle_of_its_own_and_no_challenge_while_every_game_is_offline()
    {
        var offline = new Offline();
        var clock = new TestClock(new(2026, 12, 22, 23, 59, 0, TimeSpan.Zero));
        await using var api = new AyrportApiFactory(new(), configure: web => web.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<IExploreSelector>(offline);
            services.AddSingleton<IWorkspaceDeliveryUsage>(offline);
            services.AddSingleton<IWorkspaceEntitlements>(new FakeEntitlements());
            services.AddSingleton<IMakers>(new FakeMakers());
        }));
        using var client = api.CreateClient();
        var today = (await client.GetFromJsonAsync<DailyChallenge>("/api/explore/daily"))!;
        Assert.Equal(new DateOnly(2026, 12, 22), today.Day);
        Assert.Null(today.Challenge);
        var seed = Assert.Single(offline.Seeds.Distinct());
        clock.Advance(TimeSpan.FromMinutes(2));
        var next = (await client.GetFromJsonAsync<DailyChallenge>("/api/explore/daily"))!;
        Assert.Equal(new DateOnly(2026, 12, 23), next.Day);
        Assert.NotEqual(seed, offline.Seeds[^1]);
    }
}
