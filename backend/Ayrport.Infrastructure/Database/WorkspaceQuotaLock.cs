using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>Serializes quota mutations, including workspaces owned only by the control plane.</summary>
public static class WorkspaceQuotaLock
{
    public static Task AcquireAsync(AyrportDbContext db, string workspaceId, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Workspace quota locks require a transaction.");
        var key = "ayrport:workspace-quota:" + workspaceId;
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }
}
