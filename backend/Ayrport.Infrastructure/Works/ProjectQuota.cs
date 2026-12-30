using Ayrport.Application.Works;
using Ayrport.Infrastructure.Database;

namespace Ayrport.Infrastructure.Works;

public sealed class ProjectQuota(AyrportDbContext db) : IProjectQuota
{
    public Task<bool> FitsAsync(string workspaceId, long bytes, int? limitMb, CancellationToken ct = default) =>
        RetainedStorage.FitsAsync(db, workspaceId, bytes, limitMb, ct);
}
