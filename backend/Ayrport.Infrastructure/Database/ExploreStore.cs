using Ayrport.Application.Access;
using Ayrport.Application.Gamelets;
using Ayrport.Domain.Access;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// One shuffle of everything that Explore can show: the kinds take turns, in an order that the seed draws too, and a kind that
/// has run out leaves its turns to the others. Within a kind each title has one card per round, games and stories their
/// scenes and the others themselves. The same seed gives the same shuffle on any replica, so a page only needs to know
/// where the last one ended. A title that is published or withdrawn in between moves what follows of its kind by one.
/// Source documents never enter the query. The caller authenticates gameId before requesting a specific publication.
/// </summary>
/// <remarks>
/// The order is a weighted draw: a title comes before another as often as its weight says, so a new start is always a new feed. Plays
/// count in whole days, and what the viewer does counts until the cursor's start, so that a feed keeps its order while it is read.
/// </remarks>
public sealed class ShuffledExploreSelector(AyrportDbContext db, ProfileDirectory people) : IExploreSelector
{
    /// <summary>How many days a title counts as new in <see cref="FeedSorts.Experimental"/>: by then its advantage is down to a third.</summary>
    private const double NewDays = 14;

    public async Task<IReadOnlyList<ExploreCandidate>> SelectAsync(FeedSelection feed, ShuffleCursor cursor, int take, CancellationToken ct)
    {
        var me = feed.Following ? await people.FindIdAsync(feed.Viewer, ct) : null;
        if (feed.Following && me is null) return [];
        var single = feed.GameId.HasValue;
        var game = feed.GameId.GetValueOrDefault();
        var wanted = feed.Kinds.ToArray();
        // For a visitor there is nothing to hide. No subject is empty.
        var viewer = feed.Viewer ?? "";
        var (at, week, today) = (cursor.At, cursor.At.AddDays(-CatalogSorts.PopularDays), DateOnly.FromDateTime(cursor.At.UtcDateTime));
        var firstDay = today.AddDays(-CatalogSorts.PopularDays);
        var (suited, taste) = (feed.Taste.Keys.ToArray(), feed.Taste.Values.ToArray());
        return await db.Database.SqlQuery<ExploreCandidate>($"""
            WITH open AS (
              SELECT g."Id", g."Kind", g."ActiveReleaseId", g."LiveSuitability", COALESCE(g."FirstPublishedAt", g."CreatedAt") AS "Since",
                     b."ArtifactJson" IS NOT NULL AS "Artifact"
              FROM "Games" g
              JOIN "GameReleases" b ON b."Id" = g."ActiveReleaseId" AND b."GameId" = g."Id" AND b."IsValidated"
              WHERE g."IsPublished" AND g."HiddenAt" IS NULL AND g."RetiredAt" IS NULL AND g."Audience" = 'Public'
                AND (g."LiveSuitability" = 'general' OR {feed.IncludeMature})
                AND g."Kind" = ANY ({wanted}) AND (NOT {single} OR g."Id" = {game})
                AND (NOT {feed.Following} OR EXISTS (SELECT 1 FROM "ProfileRelations" f
                    WHERE f."SourceId" = {me ?? ""} AND f."Kind" = 'follow' AND f."TargetId" = g."WorkspaceId"))
            ), playable AS (
              SELECT g."Kind", g."Id" AS "GameId", t."Id" AS "GameletId", t."ActiveRevisionId" AS "RevisionId"
              FROM open g
              JOIN "Gamelets" t ON t."GameId" = g."Id" AND t."RetiredAt" IS NULL
              JOIN "GameletRevisions" active ON active."Id" = t."ActiveRevisionId" AND active."GameletId" = t."Id"
              JOIN "ReleaseGamelets" d ON d."ReleaseId" = g."ActiveReleaseId" AND d."Slug" = t."Slug"
                  AND d."Sha256" = active."Sha256"
              WHERE ((g."Kind" = 'game' AND g."Artifact" AND d."Mode" IS NOT NULL
                          AND active."ReleaseId" = g."ActiveReleaseId" AND EXISTS (
                              SELECT 1 FROM "ReleaseFiles" f WHERE f."ReleaseId" = d."ReleaseId"
                                  AND f."Path" = 'previews/' || d."Slug" || '/index.html' AND f."Bytes" > 0))
                     OR (g."Kind" = 'game' AND NOT g."Artifact" AND d."Mode" IS NULL
                          AND d."RouteId" IS NULL AND active."ReleaseId" IS NULL)
                     OR (g."Kind" = 'story' AND d."Mode" IS NULL
                          AND (d."Suitability" = 'general' OR g."LiveSuitability" <> 'general')
                          AND d."RouteId" IS NOT NULL AND active."ReleaseId" = g."ActiveReleaseId"))
                AND (NOT {feed.ChallengesOnly} OR d."Mode" IS NULL OR d."Mode" = 'challenge')
                AND NOT ({feed.HideWon} AND (d."Mode" IS NULL OR d."Mode" = 'challenge') AND EXISTS (SELECT 1 FROM "GameletCompletions" won
                    WHERE won."Subject" = {viewer} AND won."GameletId" = t."Id" AND won."CompletedAt" <= {at}))
              UNION ALL
              SELECT g."Kind", g."Id", NULL, g."ActiveReleaseId" FROM open g WHERE g."Kind" NOT IN ('game', 'story')
            ), cards AS (
              SELECT p.*, row_number() OVER (PARTITION BY p."GameId" ORDER BY
                  hashtextextended(p."GameletId"::text, {cursor.Seed}), p."GameletId") AS "Round"
              FROM playable p
              WHERE NOT ({feed.HideSeen} AND EXISTS (SELECT 1 FROM "SeenCards" seen
                  WHERE seen."Subject" = {viewer} AND seen."CardId" = COALESCE(p."GameletId", p."GameId") AND seen."SeenAt" <= {at}))
            ), engagement AS (
              SELECT g."Id",
                (SELECT count(*) FROM "GameLikes" l WHERE l."GameId" = g."Id" AND l."CreatedAt" > {week} AND l."CreatedAt" <= {at})
                + (SELECT count(DISTINCT p."SubjectHash") FROM "GameDayPlayers" p
                    WHERE p."GameId" = g."Id" AND p."Day" >= {firstDay} AND p."Day" < {today})
                + (SELECT LEAST(COALESCE(sum(d."Plays" - d."SignedInPlays"), 0), {CatalogSorts.AnonymousPlaysCap}) FROM "GamePlayDays" d
                    WHERE d."GameId" = g."Id" AND d."Day" >= {firstDay} AND d."Day" < {today}) AS "Score"
              FROM open g WHERE {feed.Sort} <> 'random'
            ), drawn AS MATERIALIZED (
              SELECT g."Id",
                -ln(((hashtextextended(g."Id"::text, {cursor.Seed}) & 9007199254740991)::float8 + 0.5) / 9007199254740992) AS "Luck",
                (CASE {feed.Sort}
                  WHEN 'trending' THEN 1 + 1e6 * e."Score" ^ 2
                  WHEN 'personalized' THEN 1 + 1e3 * e."Score" + 1e6 * COALESCE(s."Taste", 0) ^ 2
                  WHEN 'experimental' THEN
                    (1 + 4 * exp(-GREATEST(extract(epoch FROM {at} - g."Since"), 0) / 86400 / {NewDays})) / (1 + e."Score") ^ 2
                  ELSE 1 END)::float8 AS "Weight"
              FROM open g
              LEFT JOIN engagement e ON e."Id" = g."Id"
              LEFT JOIN unnest({suited}, {taste}) AS s("Id", "Taste") ON s."Id" = g."Id"
            ), placed AS (
              SELECT c.*,
                row_number() OVER (PARTITION BY c."Kind", c."Round" ORDER BY d."Luck" / d."Weight", c."GameId") AS "Place",
                row_number() OVER (PARTITION BY c."Kind", c."Round" ORDER BY d."Luck", c."GameId") AS "Chance"
              FROM cards c JOIN drawn d ON d."Id" = c."GameId"
            ), shuffled AS (
              -- Of every five cards of a round, four come by their weight and one by chance alone.
              SELECT p.*, hashtextextended(p."Kind", {cursor.Seed}) AS "Lane",
                     row_number() OVER (PARTITION BY p."Kind" ORDER BY p."Round",
                         LEAST(5 * p."Place", 20 * p."Chance"), p."GameId") AS "Turn"
              FROM placed p
            )
            SELECT s."GameId", g."WorkspaceId", s."Kind", g."LiveTitle" AS "GameTitle", g."Slug" AS "GameSlug",
                   s."GameletId", s."RevisionId", COALESCE(t."Slug", g."Slug") AS "Slug",
                   COALESCE(r."Title", g."LiveTitle") AS "Title",
                   COALESCE(r."Objective", g."LiveDescription") AS "Objective",
                   COALESCE(r."DurationSeconds", 0) AS "DurationSeconds", r."AchievementId",
                   (b."NativeJson"::jsonb - 'text' - 'lyrics' - 'waveform' -
                       CASE WHEN btrim(b."NativeJson"::jsonb->>'excerpt') = btrim(b."NativeJson"::jsonb->>'text')
                           THEN 'excerpt' ELSE 'text' END)::text AS "NativeJson", s."Turn", s."Lane",
                   g."CreatorSale" AS "Paid", d."Mode", d."RouteId",
                   EXISTS (SELECT 1 FROM "ReleaseFiles" f WHERE f."ReleaseId" = g."ActiveReleaseId" AND f."Bytes" > 0
                       AND f."Path" = (CASE WHEN d."Mode" IS NOT NULL THEN 'previews/'
                           WHEN g."Kind" = 'story' THEN 'excerpts/' ELSE 'gamelets/' END)
                           || t."Slug" || '/index.html') AS "Standalone",
                   g."LiveColor" AS "Color", g."LiveSuitability" AS "Suitability", g."LiveContentNotes" AS "ContentNotes",
                   g."LiveWork"->>'Author' AS "Author", remix."Credit" AS "RemixCredit"
            FROM shuffled s
            JOIN "Games" g ON g."Id" = s."GameId"
            LEFT JOIN "RemixCopies" remix ON remix."GameId" = g."Id"
            LEFT JOIN "Gamelets" t ON t."Id" = s."GameletId"
            LEFT JOIN "GameletRevisions" r ON r."Id" = s."RevisionId" AND r."GameletId" = s."GameletId"
            LEFT JOIN "ReleaseGamelets" d ON d."ReleaseId" = g."ActiveReleaseId" AND d."Slug" = t."Slug"
            LEFT JOIN "GameReleases" b ON b."Id" = s."RevisionId" AND s."GameletId" IS NULL
            WHERE (s."Turn", s."Lane") > ({cursor.Turn}, {cursor.Lane})
            ORDER BY s."Turn", s."Lane"
            LIMIT {take}
            """).ToListAsync(ct);
    }
}

/// <summary>
/// How well each title suits a person: how much its labels are those of what they liked (3 points), saved (2), played and won (1
/// each), where a rare label says more than a common one (the cosine of both), and half as much again when they follow its maker.
/// </summary>
public sealed class FeedTaste(AyrportDbContext db, ProfileDirectory people) : IFeedTaste
{
    /// <summary>With fewer titles and followed makers than this there is no taste to speak of.</summary>
    private const int Least = 3;

    private const int Most = 2000;

    private sealed record Suited(Guid GameId, double Taste);

    public async Task<IReadOnlyDictionary<Guid, double>> ReadAsync(string viewer, DateTimeOffset at, CancellationToken ct)
    {
        var me = await people.FindIdAsync(viewer, ct) ?? "";
        return await db.Database.SqlQuery<Suited>($"""
            WITH history AS (
              SELECT h."GameId", sum(h."Points") AS "Points" FROM (
                SELECT "GameId", 3 AS "Points" FROM "GameLikes" WHERE "Subject" = {viewer} AND "CreatedAt" <= {at}
                UNION ALL SELECT "GameId", 2 FROM "Bookmarks" WHERE "Owner" = {viewer} AND "SavedAt" <= {at}
                UNION ALL SELECT "GameId", 1 FROM "PlayerRecentGames"
                  WHERE "Subject" = {viewer} AND ("LastPlayedAt" <= {at} OR "Plays" > 1)
                UNION ALL SELECT DISTINCT "GameId", 1 FROM "GameletCompletions" WHERE "Subject" = {viewer} AND "CompletedAt" <= {at}
              ) h GROUP BY h."GameId"
            ), followed AS (
              SELECT "TargetId" FROM "ProfileRelations" WHERE "SourceId" = {me} AND "Kind" = 'follow'
            ), open AS (
              SELECT g."Id", g."WorkspaceId", g."LiveLabels" FROM "Games" g
              WHERE g."IsPublished" AND g."HiddenAt" IS NULL AND g."RetiredAt" IS NULL AND g."Audience" = 'Public'
            ), labels AS (
              SELECT g."Id", l AS "Label" FROM open g CROSS JOIN LATERAL unnest(g."LiveLabels") l WHERE l NOT LIKE '%:false'
            ), rarity AS (
              SELECT "Label", 1.0::float8 / count(*) AS "Weight" FROM labels GROUP BY "Label"
            ), enjoyed AS (
              SELECT l AS "Label", sum(h."Points")::float8 AS "Points"
              FROM history h JOIN "Games" g ON g."Id" = h."GameId" CROSS JOIN LATERAL unnest(g."LiveLabels") l GROUP BY l
            ), matched AS (
              SELECT l."Id", sum(COALESCE(e."Points", 0) * r."Weight") / sqrt(sum(r."Weight")) /
                NULLIF((SELECT sqrt(sum(x."Points" ^ 2 * y."Weight")) FROM enjoyed x JOIN rarity y USING ("Label")), 0) AS "Match"
              FROM labels l JOIN rarity r USING ("Label") LEFT JOIN enjoyed e USING ("Label") GROUP BY l."Id"
            ), suited AS (
              SELECT o."Id" AS "GameId", LEAST(1, COALESCE(m."Match", 0) +
                CASE WHEN o."WorkspaceId" IN (SELECT "TargetId" FROM followed) THEN 0.5 ELSE 0 END)::float8 AS "Taste"
              FROM open o LEFT JOIN matched m ON m."Id" = o."Id"
              WHERE NOT EXISTS (SELECT 1 FROM history h WHERE h."GameId" = o."Id")
                AND (SELECT count(*) FROM history) + (SELECT count(*) FROM followed) >= {Least}
            )
            SELECT "GameId", "Taste" FROM suited WHERE "Taste" > 0 ORDER BY "Taste" DESC, "GameId" LIMIT {Most}
            """).ToDictionaryAsync(row => row.GameId, row => row.Taste, ct);
    }
}

public sealed class SeenCards(AyrportDbContext db) : ISeenCards
{
    public Task AddAsync(string subject, Guid cardId, DateTimeOffset at, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SeenCards" ("Subject", "CardId", "GameId", "SeenAt")
            SELECT {subject}, {cardId}, g."Id", {at} FROM "Games" g
            WHERE g."Id" = {cardId} OR g."Id" = (SELECT t."GameId" FROM "Gamelets" t WHERE t."Id" = {cardId})
            ON CONFLICT ("Subject", "CardId") DO NOTHING
            """, ct);

    public Task ClearAsync(string subject, CancellationToken ct) =>
        db.SeenCards.Where(card => card.Subject == subject).ExecuteDeleteAsync(ct);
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
