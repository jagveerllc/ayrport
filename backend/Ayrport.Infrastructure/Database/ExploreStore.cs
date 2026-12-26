using Ayrport.Application.Gamelets;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// One shuffle of everything that Explore can show: the kinds take turns, in an order that the seed draws too, and a kind that
/// has run out leaves its turns to the others. Within a kind each title has one card per round, games and stories their
/// scenes and the others themselves. The same seed gives the same shuffle on any replica, so a page only needs to know
/// where the last one ended. A title that is published or withdrawn in between moves what follows of its kind by one.
/// Source documents never enter the query. The caller authenticates gameId before requesting a specific publication.
/// </summary>
public sealed class ShuffledExploreSelector(AyrportDbContext db) : IExploreSelector
{
    public async Task<IReadOnlyList<ExploreCandidate>> SelectAsync(Guid? gameId, IReadOnlyCollection<string> kinds,
        ShuffleCursor cursor, int take, CancellationToken ct)
    {
        var single = gameId.HasValue;
        var game = gameId.GetValueOrDefault();
        var wanted = kinds.ToArray();
        return await db.Database.SqlQuery<ExploreCandidate>($"""
            WITH open AS (
              SELECT g."Id", g."Kind", g."ActiveReleaseId"
              FROM "Games" g
              WHERE g."IsPublished" AND g."HiddenAt" IS NULL AND g."RetiredAt" IS NULL AND g."Audience" = 'Public'
                AND g."LiveSuitability" = 'general' AND g."Kind" = ANY ({wanted}) AND (NOT {single} OR g."Id" = {game})
                AND EXISTS (SELECT 1 FROM "GameReleases" b
                    WHERE b."Id" = g."ActiveReleaseId" AND b."GameId" = g."Id" AND b."IsValidated")
            ), cards AS (
              SELECT g."Kind", g."Id" AS "GameId", t."Id" AS "GameletId", t."ActiveRevisionId" AS "RevisionId",
                     row_number() OVER (PARTITION BY g."Id" ORDER BY
                         hashtextextended(t."Id"::text, {cursor.Seed}), t."Id") AS "Round"
              FROM open g
              JOIN "Gamelets" t ON t."GameId" = g."Id" AND t."RetiredAt" IS NULL
              JOIN "GameletRevisions" active ON active."Id" = t."ActiveRevisionId" AND active."GameletId" = t."Id"
              WHERE EXISTS (SELECT 1 FROM "ReleaseGamelets" d
                  WHERE d."ReleaseId" = g."ActiveReleaseId" AND d."Slug" = t."Slug" AND d."Sha256" = active."Sha256"
                    AND ((g."Kind" = 'game' AND d."RouteId" IS NULL)
                        OR (g."Kind" = 'story' AND d."Suitability" = 'general' AND d."RouteId" IS NOT NULL
                            AND active."ReleaseId" = g."ActiveReleaseId")))
              UNION ALL
              SELECT g."Kind", g."Id", NULL, g."ActiveReleaseId", 1 FROM open g WHERE g."Kind" NOT IN ('game', 'story')
            ), shuffled AS (
              SELECT c.*, hashtextextended(c."Kind", {cursor.Seed}) AS "Lane",
                     row_number() OVER (PARTITION BY c."Kind" ORDER BY c."Round",
                         hashtextextended(c."GameId"::text, {cursor.Seed}), c."GameId") AS "Turn"
              FROM cards c
            )
            SELECT s."GameId", g."WorkspaceId", s."Kind", g."LiveTitle" AS "GameTitle", g."Slug" AS "GameSlug",
                   s."GameletId", s."RevisionId", COALESCE(t."Slug", g."Slug") AS "Slug",
                   COALESCE(r."Title", g."LiveTitle") AS "Title",
                   COALESCE(r."Objective", g."LiveDescription") AS "Objective",
                   COALESCE(r."DurationSeconds", 0) AS "DurationSeconds", r."AchievementId",
                   (b."NativeJson"::jsonb - 'text' - 'lyrics' - 'waveform')::text AS "NativeJson", s."Turn", s."Lane",
                   g."LiveColor" AS "Color"
            FROM shuffled s
            JOIN "Games" g ON g."Id" = s."GameId"
            LEFT JOIN "Gamelets" t ON t."Id" = s."GameletId"
            LEFT JOIN "GameletRevisions" r ON r."Id" = s."RevisionId" AND r."GameletId" = s."GameletId"
            LEFT JOIN "GameReleases" b ON b."Id" = s."RevisionId" AND s."GameletId" IS NULL
            WHERE (s."Turn", s."Lane") > ({cursor.Turn}, {cursor.Lane})
            ORDER BY s."Turn", s."Lane"
            LIMIT {take}
            """).ToListAsync(ct);
    }
}

public sealed class ExploreViewerStore(AyrportDbContext db) : IExploreViewerStore
{
    public async Task<(HashSet<Guid> Liked, HashSet<Guid> Completed)> StateAsync(string subject, Guid[] games,
        Guid[] gamelets, CancellationToken ct)
    {
        var likes = await db.GameLikes.Where(l => l.Subject == subject && games.Contains(l.GameId))
            .Select(l => l.GameId).ToHashSetAsync(ct);
        var completions = await db.GameletCompletions.Where(c => c.Subject == subject && gamelets.Contains(c.GameletId))
            .Select(c => c.GameletId).ToHashSetAsync(ct);
        return (likes, completions);
    }
}
