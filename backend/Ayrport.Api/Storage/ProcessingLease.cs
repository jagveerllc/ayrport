using Ayrport.Infrastructure.Database;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Api.Storage;

/// <summary>
/// A committed lease coordinates workers while storage and processor calls run without a checked-out
/// connection. Cancel slow work before expiry. A final locked owner check fences stale commits.
/// </summary>
internal sealed class ProcessingLease(
    AyrportDbContext db, string resource, Guid owner, CancellationTokenSource deadline) : IAsyncDisposable
{
    public CancellationToken Token => deadline.Token;

    public static async Task<ProcessingLease?> TryTakeAsync(AyrportDbContext db, string resource, CancellationToken ct)
    {
        var owner = Guid.NewGuid();
        var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ProcessingLeases" ("Resource", "Owner", "ExpiresAt")
            VALUES ({resource}, {owner}, now() + interval '20 minutes')
            ON CONFLICT ("Resource") DO UPDATE SET "Owner" = EXCLUDED."Owner", "ExpiresAt" = EXCLUDED."ExpiresAt"
            WHERE "ProcessingLeases"."ExpiresAt" <= now()
            """, ct);
        if (claimed == 0) return null;
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(18));
        return new ProcessingLease(db, resource, owner, deadline);
    }

    public Task<bool> StillHeldAsync(CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT true AS "Value" FROM "ProcessingLeases"
            WHERE "Resource" = {resource} AND "Owner" = {owner} AND "ExpiresAt" > now() FOR UPDATE
            """).SingleOrDefaultAsync(ct);

    public static Task PruneAsync(AyrportDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("""DELETE FROM "ProcessingLeases" WHERE "ExpiresAt" <= now()""", ct);

    public async ValueTask DisposeAsync()
    {
        deadline.Dispose();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "ProcessingLeases" WHERE "Resource" = {resource} AND "Owner" = {owner}
            """, timeout.Token);
    }
}
