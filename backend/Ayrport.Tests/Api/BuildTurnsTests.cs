using Ayrport.Api.Delivery;
using Ayrport.Tests.Retention;

namespace Ayrport.Tests.Api;

public sealed class BuildTurnsTests
{
    private readonly TestClock clock = new(DateTimeOffset.UnixEpoch);
    private readonly BuildTurns turns;

    public BuildTurnsTests() => turns = new(clock);

    [Fact]
    public void One_person_has_one_build_at_a_time()
    {
        using (turns.Begin("mara", out _))
        {
            Assert.Null(turns.Begin("mara", out var refusal));
            Assert.Contains("already", refusal);
            Assert.NotNull(turns.Begin("jon", out _));
        }
        Assert.NotNull(turns.Begin("mara", out _));
    }

    [Fact]
    public void Time_on_the_builders_comes_back_over_an_hour()
    {
        void Build(int minutes)
        {
            var turn = turns.Begin("mara", out var refusal);
            Assert.Equal("", refusal);
            clock.Advance(TimeSpan.FromMinutes(minutes));
            turn!.Dispose();
            turn.Dispose();
        }

        foreach (var minutes in new[] { 4, 4, 4, 4, 3, 4 }) Build(minutes);
        Assert.Null(turns.Begin("mara", out var refusal));
        Assert.EndsWith("Try again in 10 min.", refusal);
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Null(turns.Begin("mara", out _));
        clock.Advance(TimeSpan.FromMinutes(1));
        Build(4);
        clock.Advance(TimeSpan.FromHours(2));
        for (var i = 0; i < 5; i++) Build(4);
        Assert.Null(turns.Begin("mara", out _));
    }
}
