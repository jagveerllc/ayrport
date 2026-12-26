using Ayrport.Domain.Media;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Which uploads get the few places for processor Jobs next. Workspaces take turns: everybody's oldest upload, then
/// everybody's second. So a workspace that sends a thousand files at once waits for itself, and nobody else does.
/// What is inside a Job already counts as a turn.
/// </summary>
public static class ProcessingTurns
{
    /// <summary>Package uploads waiting for a Job.</summary>
    public static async Task<IReadOnlyList<Guid>> PackagesAsync(AyrportDbContext db, int take, CancellationToken ct)
    {
        var (pending, processing) = (nameof(GameUploadStatus.Pending), nameof(GameUploadStatus.Processing));
        return await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM (
                SELECT "Id", "Status", "CreatedAt",
                    row_number() OVER (PARTITION BY "WorkspaceId" ORDER BY "CreatedAt", "Id") AS "Turn"
                FROM "GameUploads" WHERE "Status" IN ({pending}, {processing})) AS active
            WHERE "Status" = {pending} ORDER BY "Turn", "CreatedAt" LIMIT {take}
            """).ToListAsync(ct);
    }

    /// <summary>Game media waiting for a Job or inside one.</summary>
    public static async Task<IReadOnlyList<Guid>> MediaAsync(AyrportDbContext db, int take, CancellationToken ct)
    {
        var (pending, processing) = (nameof(GameMediaStatus.Pending), nameof(GameMediaStatus.Processing));
        return await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM (
                SELECT m."Id", m."CreatedAt",
                    row_number() OVER (PARTITION BY g."WorkspaceId" ORDER BY m."CreatedAt", m."Id") AS "Turn"
                FROM "GameMedia" m JOIN "Games" g ON g."Id" = m."GameId"
                WHERE m."DeletedAt" IS NULL AND m."Status" IN ({pending}, {processing})) AS active
            ORDER BY "Turn", "CreatedAt" LIMIT {take}
            """).ToListAsync(ct);
    }

    /// <summary>Recordings waiting for a Job or inside one.</summary>
    public static async Task<IReadOnlyList<Guid>> TracksAsync(AyrportDbContext db, int take, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT "Id" AS "Value" FROM (
                SELECT a."Id", a."CreatedAt",
                    row_number() OVER (PARTITION BY g."WorkspaceId" ORDER BY a."CreatedAt", a."Id") AS "Turn"
                FROM "AudioAssets" a JOIN "Games" g ON g."Id" = a."GameId"
                WHERE a."Status" IN ('Pending', 'Processing')) AS active
            ORDER BY "Turn", "CreatedAt" LIMIT {take}
            """).ToListAsync(ct);
}
