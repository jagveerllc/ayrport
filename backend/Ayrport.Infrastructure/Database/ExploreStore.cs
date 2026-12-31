using Ayrport.Application.Access;
using Ayrport.Application.Previews;
using Ayrport.Application.Publishing;
using Ayrport.Domain.Access;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Ayrport.Infrastructure.Database;

/// <summary>
/// Shuffles the previews of open titles, with one of each title in every round. The same seed gives the same shuffle on any
/// replica, so a page only needs to know where the last one ended.
/// The caller checks who may open a title before it asks for the previews of that one.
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
        var single = feed.WorkId.HasValue;
        var work = feed.WorkId.GetValueOrDefault();
        // For a visitor there is nothing to hide. No subject is empty.
        var viewer = feed.Viewer ?? "";
        var (at, week, today) = (cursor.At, cursor.At.AddDays(-CatalogSorts.PopularDays), DateOnly.FromDateTime(cursor.At.UtcDateTime));
        var firstDay = today.AddDays(-CatalogSorts.PopularDays);
        var (suited, taste) = (feed.Taste.Keys.ToArray(), feed.Taste.Values.ToArray());
        var rows = await db.Database.SqlQuery<Row>($"""
            WITH open AS (
              SELECT g."Id", g."ActiveReleaseId", COALESCE(g."FirstPublishedAt", g."CreatedAt") AS "Since"
              FROM "Works" g
              JOIN "WorkReleases" b ON b."Id" = g."ActiveReleaseId" AND b."WorkId" = g."Id" AND b."IsValidated"
              WHERE g."IsPublished" AND g."HiddenAt" IS NULL AND g."RetiredAt" IS NULL AND g."Audience" = 'Public'
                AND (g."ContentAudience" <> 'mature' OR {feed.IncludeMature})
                AND (NOT {single} OR g."Id" = {work})
                AND (NOT {feed.Following} OR EXISTS (SELECT 1 FROM "ProfileRelations" f
                    WHERE f."SourceId" = {me ?? ""} AND f."Kind" = 'follow' AND f."TargetId" = g."WorkspaceId"))
            ), playable AS (
              SELECT g."Id" AS "WorkId", p."Id" AS "PreviewId"
              FROM open g
              JOIN "Previews" p ON p."WorkId" = g."Id" AND p."ReleaseId" = g."ActiveReleaseId" AND p."HiddenAt" IS NULL
              WHERE (NOT {feed.ChallengesOnly} OR p."Mode" = 'challenge')
                AND NOT ({feed.HideWon} AND p."Mode" = 'challenge' AND EXISTS (SELECT 1 FROM "PreviewCompletions" won
                    WHERE won."Subject" = {viewer} AND won."PreviewId" = p."Id" AND won."CompletedAt" <= {at}))
            ), cards AS (
              SELECT p.*, row_number() OVER (PARTITION BY p."WorkId" ORDER BY
                  hashtextextended(p."PreviewId"::text, {cursor.Seed}), p."PreviewId") AS "Round"
              FROM playable p
              WHERE NOT ({feed.HideSeen} AND EXISTS (SELECT 1 FROM "SeenCards" seen
                  WHERE seen."Subject" = {viewer} AND seen."CardId" = p."PreviewId" AND seen."SeenAt" <= {at}))
            ), engagement AS (
              SELECT g."Id",
                (SELECT count(*) FROM "WorkLikes" l WHERE l."WorkId" = g."Id" AND l."CreatedAt" > {week} AND l."CreatedAt" <= {at})
                + (SELECT count(DISTINCT p."SubjectHash") FROM "WorkDayPlayers" p
                    WHERE p."WorkId" = g."Id" AND p."Day" >= {firstDay} AND p."Day" < {today})
                + (SELECT LEAST(COALESCE(sum(d."Plays" - d."SignedInPlays"), 0), {CatalogSorts.AnonymousPlaysCap}) FROM "WorkPlayDays" d
                    WHERE d."WorkId" = g."Id" AND d."Day" >= {firstDay} AND d."Day" < {today}) AS "Score"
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
                row_number() OVER (PARTITION BY c."Round" ORDER BY d."Luck" / d."Weight", c."WorkId") AS "Place",
                row_number() OVER (PARTITION BY c."Round" ORDER BY d."Luck", c."WorkId") AS "Chance"
              FROM cards c JOIN drawn d ON d."Id" = c."WorkId"
            ), shuffled AS (
              -- Of every five cards of a round, four come by their weight and one by chance alone.
              SELECT p.*, row_number() OVER (ORDER BY p."Round", LEAST(5 * p."Place", 20 * p."Chance"), p."WorkId") AS "Turn"
              FROM placed p
            )
            SELECT s."WorkId", g."WorkspaceId", g."Title" AS "WorkTitle", g."Slug" AS "WorkSlug", p."ReleaseId",
                   s."PreviewId", p."Name" AS "Preview", p."NamesFiles", g."ContentAudience" AS "Audience", g."ContentNotes" AS "Notes",
                   s."Turn", g."CreatorSale" AS "Paid", remix."Credit" AS "RemixCredit"
            FROM shuffled s
            JOIN "Works" g ON g."Id" = s."WorkId"
            JOIN "Previews" p ON p."Id" = s."PreviewId"
            LEFT JOIN "RemixCopies" remix ON remix."WorkId" = g."Id"
            WHERE s."Turn" > {cursor.Turn}
            ORDER BY s."Turn"
            LIMIT {take}
            """).ToListAsync(ct);
        return [.. rows.Select(row => new ExploreCandidate(row.WorkId, row.WorkspaceId, row.WorkTitle, row.WorkSlug, row.ReleaseId,
            row.PreviewId, row.Preview, row.NamesFiles, new ContentRating(row.Audience, row.Notes), row.Turn, row.Paid, row.RemixCredit))];
    }

    private sealed record Row(Guid WorkId, string WorkspaceId, string WorkTitle, string WorkSlug, Guid ReleaseId, Guid PreviewId,
        string Preview, bool NamesFiles, string Audience, string[] Notes, long Turn, bool Paid, string? RemixCredit);

    public async Task<IReadOnlyDictionary<Guid, WorkContents>> ReadAsync(IReadOnlyCollection<Guid> releases, CancellationToken ct) =>
        await db.WorkReleases.AsNoTracking().Where(r => releases.Contains(r.Id) && r.IsValidated)
            .Select(r => new { r.Id, r.ContentsJson }).ToDictionaryAsync(r => r.Id, r => WorkContents.Read(r.ContentsJson!), ct);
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

    private sealed record Suited(Guid WorkId, double Taste);

    public async Task<IReadOnlyDictionary<Guid, double>> ReadAsync(string viewer, DateTimeOffset at, CancellationToken ct)
    {
        var me = await people.FindIdAsync(viewer, ct) ?? "";
        return await db.Database.SqlQuery<Suited>($"""
            WITH history AS (
              SELECT h."WorkId", sum(h."Points") AS "Points" FROM (
                SELECT "WorkId", 3 AS "Points" FROM "WorkLikes" WHERE "Subject" = {viewer} AND "CreatedAt" <= {at}
                UNION ALL SELECT "WorkId", 2 FROM "Bookmarks" WHERE "Owner" = {viewer} AND "SavedAt" <= {at}
                UNION ALL SELECT "WorkId", 1 FROM "PlayerRecentWorks"
                  WHERE "Subject" = {viewer} AND ("LastPlayedAt" <= {at} OR "Plays" > 1)
                UNION ALL SELECT DISTINCT "WorkId", 1 FROM "PreviewCompletions" WHERE "Subject" = {viewer} AND "CompletedAt" <= {at}
              ) h GROUP BY h."WorkId"
            ), followed AS (
              SELECT "TargetId" FROM "ProfileRelations" WHERE "SourceId" = {me} AND "Kind" = 'follow'
            ), open AS (
              SELECT g."Id", g."WorkspaceId", g."Labels" FROM "Works" g
              WHERE g."IsPublished" AND g."HiddenAt" IS NULL AND g."RetiredAt" IS NULL AND g."Audience" = 'Public'
            ), labels AS (
              SELECT g."Id", l AS "Label" FROM open g CROSS JOIN LATERAL unnest(g."Labels") l WHERE l NOT LIKE '%:false'
            ), rarity AS (
              SELECT "Label", 1.0::float8 / count(*) AS "Weight" FROM labels GROUP BY "Label"
            ), enjoyed AS (
              SELECT l AS "Label", sum(h."Points")::float8 AS "Points"
              FROM history h JOIN "Works" g ON g."Id" = h."WorkId" CROSS JOIN LATERAL unnest(g."Labels") l GROUP BY l
            ), matched AS (
              SELECT l."Id", sum(COALESCE(e."Points", 0) * r."Weight") / sqrt(sum(r."Weight")) /
                NULLIF((SELECT sqrt(sum(x."Points" ^ 2 * y."Weight")) FROM enjoyed x JOIN rarity y USING ("Label")), 0) AS "Match"
              FROM labels l JOIN rarity r USING ("Label") LEFT JOIN enjoyed e USING ("Label") GROUP BY l."Id"
            ), suited AS (
              SELECT o."Id" AS "WorkId", LEAST(1, COALESCE(m."Match", 0) +
                CASE WHEN o."WorkspaceId" IN (SELECT "TargetId" FROM followed) THEN 0.5 ELSE 0 END)::float8 AS "Taste"
              FROM open o LEFT JOIN matched m ON m."Id" = o."Id"
              WHERE NOT EXISTS (SELECT 1 FROM history h WHERE h."WorkId" = o."Id")
                AND (SELECT count(*) FROM history) + (SELECT count(*) FROM followed) >= {Least}
            )
            SELECT "WorkId", "Taste" FROM suited WHERE "Taste" > 0 ORDER BY "Taste" DESC, "WorkId" LIMIT {Most}
            """).ToDictionaryAsync(row => row.WorkId, row => row.Taste, ct);
    }
}

public sealed class SeenCards(AyrportDbContext db) : ISeenCards
{
    public Task AddAsync(string subject, Guid cardId, DateTimeOffset at, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SeenCards" ("Subject", "CardId", "WorkId", "SeenAt")
            SELECT {subject}, t."Id", t."WorkId", {at} FROM "Previews" t WHERE t."Id" = {cardId}
            ON CONFLICT ("Subject", "CardId") DO NOTHING
            """, ct);

    public Task ClearAsync(string subject, CancellationToken ct) =>
        db.SeenCards.Where(card => card.Subject == subject).ExecuteDeleteAsync(ct);
}

public sealed class ExploreViewerStore(AyrportDbContext db) : IExploreViewerStore
{
    public async Task<(HashSet<Guid> Liked, HashSet<Guid> Completed)> StateAsync(string subject, Guid[] works,
        Guid[] previews, CancellationToken ct)
    {
        var likes = await db.WorkLikes.Where(l => l.Subject == subject && works.Contains(l.WorkId))
            .Select(l => l.WorkId).ToHashSetAsync(ct);
        var completions = await db.PreviewCompletions.Where(c => c.Subject == subject && previews.Contains(c.PreviewId))
            .Select(c => c.PreviewId).ToHashSetAsync(ct);
        return (likes, completions);
    }
}
