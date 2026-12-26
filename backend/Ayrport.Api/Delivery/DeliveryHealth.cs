using System.Diagnostics.Metrics;

namespace Ayrport.Api.Delivery;

public enum DeliveryAction { Game, Gamelet, Story, Excerpt, Continue, Preview, Prefetch, Save }

/// <summary>Only bounded server-selected dimensions are observable. Never record save contents,
/// readers, titles, routes, query strings, launch/session secrets or token details.</summary>
public sealed class DeliveryHealth(ILogger<DeliveryHealth> log) : BackgroundService
{
    private static readonly Meter Meter = new("Ayrport.Delivery");
    private static readonly Counter<long> Requests = Meter.CreateCounter<long>("ayrport.delivery.requests");
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private sealed class Activity
    {
        public long Attempts;
        public long Errors;
        public bool PreviousHigh;
    }

    private readonly Dictionary<DeliveryAction, Activity> actions =
        Enum.GetValues<DeliveryAction>().ToDictionary(action => action, _ => new Activity());

    public static void Track(HttpContext http, DeliveryAction action)
    {
        var health = http.RequestServices.GetRequiredService<DeliveryHealth>();
        http.Response.OnCompleted(() =>
        {
            health.Record(action, http.Response.StatusCode);
            return Task.CompletedTask;
        });
    }

    public void Record(DeliveryAction action, int status)
    {
        var failed = status == 429 || status >= 500;
        var rejected = status >= 400 && !failed;
        Requests.Add(1, new("action", action.ToString()),
            new("result", rejected ? "rejected" : failed ? "error" : "ok"));
        // Denied access, stale revisions and conflicts require user review, not an outage page.
        if (rejected) return;
        var counts = actions[action];
        lock (counts)
        {
            counts.Attempts++;
            if (failed) counts.Errors++;
        }
    }

    public void CloseWindow()
    {
        foreach (var (action, counts) in actions)
        {
            long attempts, errors;
            bool sustained;
            lock (counts)
            {
                attempts = counts.Attempts;
                errors = counts.Errors;
                counts.Attempts = counts.Errors = 0;
                var high = errors * 100 > attempts;
                sustained = high && counts.PreviousHigh;
                counts.PreviousHigh = high;
            }
            if (attempts == 0) continue;
            if (sustained)
                log.LogError(new EventId(7112, "DeliveryStop"),
                    "{Action} failed above 1% for two consecutive windows. Last five minutes {Errors}/{Attempts}.",
                    action, errors, attempts);
            else
                log.LogInformation(new EventId(7111, "DeliverySummary"),
                    "{Action} delivery last five minutes {Errors}/{Attempts} errors.", action, errors, attempts);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken)) CloseWindow();
    }
}
