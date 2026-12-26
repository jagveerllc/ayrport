using Ayrport.Api.Startup;
using Ayrport.Application.Access;
using Ayrport.Application.Delivery;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.Delivery;

/// <summary>
/// Counts what is downloaded twice: for the visitor, who gets a share of the workspace's month
/// (<see cref="SubjectRateLimits.TryDownload"/>), then for the workspace (<see cref="WorkspaceDownloads"/>). The workspace's
/// own members need no share. Only at its end is it worth asking Accounts whether this is one of them.
/// </summary>
public sealed class VisitorDownloads(WorkspaceDownloads downloads, SubjectRateLimits limits, IWorkspaceMemberships memberships,
    IHttpContextAccessor accessor) : IDeliveryMeter
{
    public async Task<DownloadRoom> CountAsync(string workspaceId, int? limitMb, string? subject, long bytes,
        CancellationToken ct = default) =>
        !await AllowsAsync(workspaceId, limitMb, subject, (visitor, limit) => limits.TryDownload(visitor, workspaceId, limit, bytes), ct)
            ? DownloadRoom.VisitorSpent
        : await downloads.TryCountAsync(workspaceId, limitMb, subject, bytes, ct) ? DownloadRoom.Counted
        : DownloadRoom.MonthSpent;

    public Task<bool> MayStartAsync(string workspaceId, int? limitMb, string? subject, CancellationToken ct = default) =>
        AllowsAsync(workspaceId, limitMb, subject, (visitor, limit) => limits.HasShareLeft(visitor, workspaceId, limit), ct);

    private async Task<bool> AllowsAsync(string workspaceId, int? limitMb, string? subject, Func<string, int, bool> share, CancellationToken ct) =>
        limitMb is not { } limit || accessor.HttpContext is not { } http || share(RateLimits.Partition(subject, http), limit) ||
        subject is not null && await memberships.GetAsync(workspaceId, subject, ct) is not null;
}
