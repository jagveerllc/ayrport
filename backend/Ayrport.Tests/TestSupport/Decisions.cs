using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.TestSupport;

/// <summary>A moderator's decision in Accounts, as it reaches Ayrport with the feed, and saved as the worker does.</summary>
public static class Decisions
{
    public static async Task DecideAsync(this IServiceProvider services, string kind, Guid itemId, bool hidden)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IReportableContent>().SetHiddenAsync(
            new ReportDecision(1, kind, itemId.ToString(), null, hidden, DateTimeOffset.UtcNow), CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<AyrportDbContext>().SaveChangesAsync();
    }
}
