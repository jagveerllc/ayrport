using Ayrport.Infrastructure.Database;
using Ayrport.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using static Ayrport.Tests.Media.WorkMediaApi;

namespace Ayrport.Tests.Media;

/// <summary>What the operator pays for media jobs in a day.</summary>
public sealed class ProviderBudgetTests
{
    [PostgresFact]
    public async Task A_ceiling_holds_for_the_installation_a_workspace_and_a_person_until_the_day_and_its_jobs_are_over()
    {
        await using var api = await StartAsync();
        var budget = new ProviderBudget { InstallationMicros = 200, WorkspaceMicros = 120, PersonMicros = 100 };
        var noon = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
        Task<bool> Fits(string person, string workspace, long amount, DateTimeOffset? at = null, Guid? own = null) =>
            api.DbAsync(db => budget.FitsAsync(db, person, workspace, amount, at ?? noon, NullLogger.Instance, default, own));
        async Task<Guid> Spend(string person, string workspace, long amount)
        {
            var id = Guid.NewGuid();
            await api.DbAsync(async db =>
            {
                db.Add(new MediaCharge
                {
                    Id = id, Request = id.ToString("N"), Person = person, Workspace = workspace, CostMicros = amount, CreatedAt = noon,
                    Until = noon.AddHours(13)
                });
                await db.SaveChangesAsync();
            });
            return id;
        }

        Assert.True(await Fits("one", "a", 100));
        Assert.False(await Fits("one", "a", 101));
        var first = await Spend("one", "a", 80);
        Assert.False(await Fits("one", "b", 21));
        Assert.True(await Fits("one", "b", 20));
        Assert.True(await Fits("one", "a", 100, own: first));
        Assert.False(await Fits("two", "a", 41));
        Assert.True(await Fits("two", "a", 40));
        await Spend("three", "b", 100);
        Assert.False(await Fits("four", "c", 21));

        // The next day starts at zero, but for jobs that may still be running.
        Assert.False(await Fits("four", "c", 21, noon.AddHours(12.5)));
        Assert.True(await Fits("one", "a", 100, noon.AddHours(13)));

        budget = new ProviderBudget { InstallationMicros = 200, WorkspaceMicros = 120 };
        Assert.False(await Fits("five", "d", 1, noon.AddDays(5)));
    }
}
