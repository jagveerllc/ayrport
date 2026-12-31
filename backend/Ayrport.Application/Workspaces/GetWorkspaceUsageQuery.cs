using Ayrport.Application.Access;
using Ayrport.Domain.Access;
using Jagveer.Platform.Runtime.Downloads;
using MediatR;

namespace Ayrport.Application.Workspaces;

/// <summary>What a workspace uses, counted as its limits count it.</summary>
/// <param name="OfflineWorks">Those that went offline with its right to publish (<see cref="Publishing.TitleState.Offline"/>).</param>
/// <param name="Hidden">A moderator hid everything it makes public.</param>
public sealed record WorkspaceUsageCounts(int Works, int PublishedWorks, int OfflineWorks, long RetainedBytes,
    long DeliveredBytes, bool Hidden = false);

public interface IWorkspaceUsageStore
{
    /// <summary>
    /// The workspace's works, its published works, its retained bytes (release files and image renditions, as the
    /// <c>retained_bytes_mb</c> checks count them) and what was downloaded of them this month.
    /// </summary>
    Task<WorkspaceUsageCounts> GetAsync(string workspaceId, CancellationToken ct = default);

    /// <summary>What its files take, for the page of that name in its settings.</summary>
    Task<FilesUsage> GetFilesAsync(string workspaceId, CancellationToken ct = default);
}

/// <summary>
/// A workspace's usage against its limits, for its editors. <see cref="Hidden"/>: a moderator hid everything it makes
/// public.
/// </summary>
public sealed record WorkspaceUsageView(int Works, int PublishedWorks, int OfflineWorks, long RetainedBytes,
    long DeliveredBytesThisMonth, IReadOnlyDictionary<string, int?> Limits, DateTimeOffset? PaidThrough, bool Hidden);

/// <summary>
/// <c>GET /api/workspaces/{workspaceId}/usage</c>: for the workspace's editors (not Viewers), its counts this month,
/// its limits and the end of its publishing right. Null for anyone else.
/// </summary>
public sealed record GetWorkspaceUsageQuery(string? Subject, string WorkspaceId) : IRequest<WorkspaceUsageView?>;

public sealed class GetWorkspaceUsageQueryHandler(
    IWorkspaceMemberships memberships, IWorkspaceEntitlements entitlements, IWorkspaceUsageStore usage)
    : IRequestHandler<GetWorkspaceUsageQuery, WorkspaceUsageView?>
{
    public async Task<WorkspaceUsageView?> Handle(GetWorkspaceUsageQuery request, CancellationToken cancellationToken)
    {
        if (request.Subject is null || await memberships.GetAsync(request.WorkspaceId, request.Subject,
                cancellationToken) is not { Role: not WorkspaceRole.Viewer })
            return null;
        var entitlement = await entitlements.GetAsync(request.WorkspaceId, cancellationToken);
        var counts = await usage.GetAsync(request.WorkspaceId, cancellationToken);
        return new WorkspaceUsageView(counts.Works, counts.PublishedWorks, counts.OfflineWorks, counts.RetainedBytes,
            counts.DeliveredBytes, entitlement?.Limits ?? new Dictionary<string, int?>(), entitlement?.PaidThrough,
            counts.Hidden);
    }
}

/// <summary>
/// <c>GET /api/workspaces/{slug}/files/usage</c>: the storage and downloads that the workspace's files take, for all its
/// members. Null for anyone else.
/// </summary>
public sealed record GetFilesUsageQuery(string? Subject, string Slug) : IRequest<FilesUsage?>;

public sealed class GetFilesUsageQueryHandler(IWorkspaceDirectory workspaces, IWorkspaceUsageStore usage)
    : IRequestHandler<GetFilesUsageQuery, FilesUsage?>
{
    public async Task<FilesUsage?> Handle(GetFilesUsageQuery request, CancellationToken cancellationToken) =>
        request.Subject is not null && (await workspaces.ListAsync(request.Subject, cancellationToken))
            .FirstOrDefault(w => w.Slug == request.Slug) is { } workspace
            ? await usage.GetFilesAsync(workspace.Id, cancellationToken)
            : null;
}
