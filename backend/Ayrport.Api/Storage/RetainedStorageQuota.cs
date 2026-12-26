using Ayrport.Infrastructure.Database;

namespace Ayrport.Api.Storage;

public sealed class RetainedQuotaExceededException : Exception;

public static class RetainedStorageQuota
{
    /// <summary>
    /// Throws <see cref="RetainedQuotaExceededException"/> unless <paramref name="additionalBytes"/> more fit under the
    /// workspace's <c>retained_bytes_mb</c> (<see cref="RetainedStorage"/>: release files and image renditions).
    /// </summary>
    public static async Task EnsureFitsAsync(AyrportDbContext db, string workspaceId,
        long additionalBytes, int? limitMb, CancellationToken ct)
    {
        if (!await RetainedStorage.FitsAsync(db, workspaceId, additionalBytes, limitMb, ct))
            throw new RetainedQuotaExceededException();
    }
}
