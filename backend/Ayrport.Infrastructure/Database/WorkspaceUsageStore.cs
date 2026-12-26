using Ayrport.Application.Publishing;
using Ayrport.Application.Workspaces;
using Jagveer.Platform.Runtime.Downloads;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>A workspace's usage (<see cref="IWorkspaceUsageStore"/>).</summary>
public sealed class WorkspaceUsageStore(AyrportDbContext db, DownloadMeter downloads, CatalogOptions catalog) : IWorkspaceUsageStore
{
    public async Task<WorkspaceUsageCounts> GetAsync(string workspaceId, CancellationToken ct = default)
    {
        var games = await db.Games.CountAsync(g => g.WorkspaceId == workspaceId && g.RetiredAt == null, ct);
        var published = await db.Games.CountAsync(g => g.WorkspaceId == workspaceId && g.IsPublished, ct);
        var offline = await StudioTitle.In(db, workspaceId, catalog).CountAsync(StudioTitle.Is(TitleState.Offline), ct);
        // Release files and image renditions, exactly as the retained_bytes_mb checks count them.
        var files = await GetFilesAsync(workspaceId, ct);
        var hidden = await db.Set<Profile>().AnyAsync(p => p.Id == workspaceId && p.Hidden, ct);
        return new WorkspaceUsageCounts(games, published, offline, files.StoredBytes, files.DownloadedBytes, hidden);
    }

    public async Task<FilesUsage> GetFilesAsync(string workspaceId, CancellationToken ct = default) =>
        await downloads.UsageAsync(workspaceId, await RetainedStorage.UsedBytesAsync(db, workspaceId, ct), ct);
}
