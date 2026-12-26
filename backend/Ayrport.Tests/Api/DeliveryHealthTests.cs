using Ayrport.Api.Delivery;
using Ayrport.Application.Delivery;
using Microsoft.Extensions.Logging;

namespace Ayrport.Tests.Api;

public sealed class DeliveryHealthTests
{
    private sealed class RecordingLog : ILogger<DeliveryHealth>
    {
        public List<(int Code, string Message)> Entries { get; } = [];
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> format) => Entries.Add((id.Id, format(state, exception)));
        public bool IsEnabled(LogLevel level) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    }

    [Fact]
    public void Optional_traffic_stops_at_seventy_percent_and_can_be_killed_independently()
    {
        const long mib = 1024 * 1024;
        Assert.True(DeliveryBudget.AllowWarmup(7 * mib - 1, 10, false));
        Assert.False(DeliveryBudget.AllowWarmup(7 * mib, 10, false));
        Assert.False(DeliveryBudget.AllowWarmup(9 * mib, 10, false));
        Assert.False(DeliveryBudget.AllowWarmup(0, 0, false));
        Assert.False(DeliveryBudget.AllowWarmup(0, null, true));
        Assert.True(DeliveryBudget.AllowWarmup(long.MaxValue, null, false));
    }

    [Theory]
    [InlineData(DeliveryAction.Save)]
    [InlineData(DeliveryAction.Story)]
    [InlineData(DeliveryAction.Excerpt)]
    public void Stop_on_sustained_failures_across_separate_windows_per_operation(DeliveryAction action)
    {
        var log = new RecordingLog();
        using var health = new DeliveryHealth(log);
        void Window(int errors)
        {
            for (var i = 0; i < 100; i++) health.Record(action, i < errors ? 503 : 200);
            health.Record(action, 409);
            health.Record(action, 404);
            health.Record(DeliveryAction.Preview, 200);
            health.CloseWindow();
        }
        Window(1);
        Window(1);
        Window(2);
        health.CloseWindow();
        Window(2);
        Assert.DoesNotContain(log.Entries, e => e.Code == 7112);
        Window(2);
        var alert = Assert.Single(log.Entries, e => e.Code == 7112);
        Assert.Contains(action.ToString(), alert.Message);
        Assert.Contains("2/100", alert.Message);
        Window(0);
        Window(3);
        Assert.Single(log.Entries, e => e.Code == 7112);
    }
}
