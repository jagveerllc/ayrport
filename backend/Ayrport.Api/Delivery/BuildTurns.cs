namespace Ayrport.Api.Delivery;

/// <summary>
/// How much one person can have built, so that the few places of the builders are there for everybody: one thing at a time, and
/// <see cref="PerHour"/> of building, which comes back over an hour. Each server counts for itself.
/// </summary>
public sealed class BuildTurns(TimeProvider clock)
{
    public static readonly TimeSpan PerHour = TimeSpan.FromMinutes(20);

    private sealed record Person(TimeSpan Used, DateTimeOffset At, bool Building);

    private readonly Lock gate = new();
    private readonly Dictionary<string, Person> people = [];

    /// <summary>Dispose the turn when the build is over, however it ended. Without a turn, <paramref name="refusal"/> tells the person why.</summary>
    public IDisposable? Begin(string subject, out string refusal)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            foreach (var (known, person) in people.Where(one => !one.Value.Building && Used(one.Value, now) == TimeSpan.Zero).ToArray())
                people.Remove(known);
            var mine = people.GetValueOrDefault(subject) ?? new(TimeSpan.Zero, now, false);
            var over = Used(mine, now) - PerHour;
            refusal = mine.Building ? "Something of yours is being built already. Wait until it is done."
                : over >= TimeSpan.Zero ? $"You have used your time on the builders for now. Try again in {Math.Floor(over.TotalMinutes * Rate) + 1:0} min."
                : "";
            if (refusal != "") return null;
            people[subject] = new(Used(mine, now), now, true);
            return new Turn(this, subject);
        }
    }

    /// <summary>In how many minutes one used minute comes back.</summary>
    private static readonly double Rate = TimeSpan.FromHours(1) / PerHour;

    private static TimeSpan Used(Person person, DateTimeOffset now)
    {
        var used = person.Building ? person.Used : person.Used - (now - person.At) / Rate;
        return used > TimeSpan.Zero ? used : TimeSpan.Zero;
    }

    private void End(string subject)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            var mine = people[subject];
            people[subject] = new(mine.Used + (now - mine.At), now, false);
        }
    }

    private sealed class Turn(BuildTurns turns, string subject) : IDisposable
    {
        private int ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref ended, 1) == 0) turns.End(subject);
        }
    }
}
