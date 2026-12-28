using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>What a processor Job is for.</summary>
public enum ProcessingKind { Package, Media, Track }

/// <summary>An upload that needs the processing worker. <paramref name="Started"/>: it is inside a Job, or its Job has finished.</summary>
public sealed record ProcessingTurn(ProcessingKind Kind, Guid Id, bool Started);

/// <summary>
/// What the processing worker looks at next: everything that was started, since a finished Job holds a place until its result
/// is collected, and then the uploads that wait for one of the few places. For those, workspaces take turns: everybody's
/// first upload, then everybody's second. So a workspace that sends a thousand files at once waits for itself, and nobody
/// else does. What was started counts as a turn already, and a workspace's builds come before its pictures and recordings.
/// A collection's cover belongs to a person, who takes turns like a workspace.
/// </summary>
public static class ProcessingTurns
{
    /// <summary><paramref name="waiting"/> is the most uploads without a place to return.</summary>
    public static async Task<IReadOnlyList<ProcessingTurn>> NextAsync(AyrportDbContext db, bool tracks, int waiting, CancellationToken ct) =>
        await db.Database.SqlQuery<ProcessingTurn>($"""
            WITH active AS (
                SELECT {(int)ProcessingKind.Package} AS "Kind", "Id", "WorkspaceId", "Status", "CreatedAt" FROM "GameUploads"
                WHERE "Status" IN ('Pending', 'Processing')
                UNION ALL
                SELECT {(int)ProcessingKind.Media}, m."Id", COALESCE(g."WorkspaceId", m."CreatedBySubject"), m."Status", m."CreatedAt"
                FROM "GameMedia" m LEFT JOIN "Games" g ON g."Id" = m."GameId"
                WHERE m."DeletedAt" IS NULL AND m."Status" IN ('Pending', 'Processing')
                UNION ALL
                SELECT {(int)ProcessingKind.Track}, a."Id", g."WorkspaceId", a."Status", a."CreatedAt"
                FROM "AudioAssets" a JOIN "Games" g ON g."Id" = a."GameId"
                WHERE {tracks} AND a."Status" IN ('Pending', 'Processing')
            ), turns AS (
                SELECT *, "Status" = 'Processing' AS "Started", row_number() OVER (PARTITION BY "WorkspaceId"
                    ORDER BY "Status" = 'Pending', "Kind" <> {(int)ProcessingKind.Package}, "CreatedAt", "Id") AS "Turn"
                FROM active
            ), places AS (
                SELECT *, row_number() OVER (PARTITION BY "Started" ORDER BY "Turn", "CreatedAt", "Id") AS "Place" FROM turns
            )
            SELECT "Kind", "Id", "Started" FROM places WHERE "Started" OR "Place" <= {waiting}
            ORDER BY "Started" DESC, "Place"
            """).ToListAsync(ct);
}
