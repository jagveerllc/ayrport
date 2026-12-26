using System.Runtime.CompilerServices;
using Ayrport.Application.Access;
using Ayrport.Infrastructure.Database;
using Jagveer.Platform.Runtime.Downloads;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ayrport.Tests.TestSupport;

public static class TestDownloads
{
    /// <summary>What a server has sent of a workspace's titles this month, without what its meter took ahead of the next downloads.</summary>
    public static async Task<long> SentAsync(this IServiceProvider server, AyrportDbContext db, string workspaceId) =>
        await db.Downloads.AsNoTracking().Where(u => u.WorkspaceId == workspaceId).SumAsync(u => u.Bytes) -
        Unused(server.GetRequiredService<DownloadMeter>(), workspaceId);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Unused")]
    private static extern long Unused(DownloadMeter meter, string workspaceId);

    /// <summary>What was downloaded of a workspace this month.</summary>
    public static DownloadUsage Of(string workspaceId, long bytes, DateTimeOffset now) =>
        new() { WorkspaceId = workspaceId, Month = new DateOnly(now.Year, now.Month, 1), Bytes = bytes };
}

/// <summary>Nothing was downloaded of any workspace yet.</summary>
public sealed class NoDownloads : IWorkspaceDeliveryUsage
{
    public Task<IReadOnlyDictionary<string, long>> GetManyAsync(IReadOnlyCollection<string> workspaceIds,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, long>>(new Dictionary<string, long>());
}
