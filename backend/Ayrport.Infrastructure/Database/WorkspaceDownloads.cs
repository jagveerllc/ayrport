using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Jagveer.Platform.Runtime.Downloads;

namespace Ayrport.Infrastructure.Database;

/// <summary>What is downloaded of each workspace's titles, counted by the shared <see cref="DownloadMeter"/>.</summary>
public sealed class WorkspaceDownloads(DownloadMeter meter, IWorkspaceMemberships memberships)
    : IDeliveryMeter, IWorkspaceDeliveryUsage
{
    public async Task<bool> TryCountAsync(string workspaceId, int? limitMb, string? subject, long bytes,
        CancellationToken ct = default) =>
        await meter.TryCountAsync(workspaceId, limitMb, member: false, bytes, ct) ||
        // Only at the limit is it worth asking Accounts whether this is one of the workspace's own people.
        subject is not null && await memberships.GetAsync(workspaceId, subject, ct) is not null &&
        await meter.TryCountAsync(workspaceId, limitMb, member: true, bytes, ct);

    public Task<IReadOnlyDictionary<string, long>> GetManyAsync(IReadOnlyCollection<string> workspaceIds,
        CancellationToken cancellationToken = default) =>
        meter.ReadAsync(workspaceIds, cancellationToken);
}
