-- Run with psql -X -v ON_ERROR_STOP=1 -f tools/artifacts/check-cutover.sql.
-- This is a gate, not a converter. No titles, user IDs or source files are printed.
\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL TIME ZONE 'UTC';
SET LOCAL statement_timeout = '90s';
SET LOCAL search_path = pg_catalog, public;

-- Stable fingerprints compare snapshots across migrations or restores.
WITH fingerprints(part, row_hash) AS (
  -- Hash the complete row before aggregation so a restored digest field cannot
  -- conceal altered source, ownership, retention or preview metadata. No row leaves the server.
  SELECT 'title access', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "Games" r
  UNION ALL
  SELECT 'release', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "GameReleases" r
  UNION ALL
  SELECT 'release revision', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "ReleaseRevisions" r
  UNION ALL
  SELECT 'release file', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "ReleaseFiles" r
  UNION ALL
  SELECT 'project', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "ProjectSources" r
  UNION ALL
  SELECT 'project file link', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "ProjectSourceFiles" r
  UNION ALL
  SELECT 'draft', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "WorkDrafts" r
  UNION ALL
  SELECT 'draft file', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "WorkDraftFiles" r
  UNION ALL
  SELECT 'preview', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "Gamelets" r
  UNION ALL
  SELECT 'preview declaration', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "ReleaseGamelets" r
  UNION ALL
  SELECT 'preview revision', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "GameletRevisions" r
  UNION ALL
  SELECT 'media ledger', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "MediaCharges" r
  UNION ALL
  SELECT 'media job', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "MediaJobs" r
  UNION ALL
  SELECT 'provider ledger', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "ProviderReservations" r
  UNION ALL
  SELECT 'account erasure', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "DeletedAccounts" r
  UNION ALL
  SELECT 'play grant', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "GamePlayGrants" r
  UNION ALL
  SELECT 'schema', sha256(convert_to("MigrationId", 'UTF8')) FROM "__EFMigrationsHistory"
)
SELECT part, count(*) AS records,
       encode(sha256(string_agg(row_hash, ''::bytea ORDER BY row_hash)), 'hex') AS fingerprint
FROM fingerprints GROUP BY part ORDER BY part;

WITH issues AS (
  -- What is left of a deleted title is never shown or opened.
  SELECT 'unsupported title' AS problem FROM "Games" WHERE "Kind" <> 'game' AND "RetiredAt" IS NULL
  UNION ALL
  -- Retention clears the manifest on tombstones. Their full rows still participate
  -- in the fingerprint and an active pointer to a tombstone is always invalid.
  SELECT 'unsupported release' FROM "GameReleases" WHERE "IsValidated" AND
    ("ArtifactJson"::jsonb ->> 'schemaVersion') IS DISTINCT FROM '3'
  UNION ALL
  SELECT 'unsupported draft' FROM "WorkDrafts" WHERE
    ("Content"::jsonb ->> 'kit') IS DISTINCT FROM 'artifact-v1'
  UNION ALL
  SELECT 'unsupported source' FROM "ProjectSources" WHERE
    "Compiler" NOT IN ('static-v1/full', 'godot-v1/full', 'web-v1/full')
  UNION ALL
  SELECT 'unfinished upload' FROM "GameUploads" WHERE "Status" IN ('Pending', 'Processing')
  UNION ALL
  SELECT 'missing or invalid release' FROM "Games" g WHERE g."ActiveReleaseId" IS NOT NULL AND
    NOT EXISTS (SELECT FROM "GameReleases" r WHERE r."Id" = g."ActiveReleaseId"
      AND r."GameId" = g."Id" AND r."IsValidated")
  UNION ALL
  SELECT 'missing release inventory' FROM "GameReleases" r WHERE r."IsValidated" AND
    2 <> (SELECT count(*) FROM "ReleaseFiles" f WHERE f."ReleaseId" = r."Id"
          AND f."Path" IN ('index.html', 'ayrport-game.json') AND f."Bytes" > 0)
  UNION ALL
  SELECT 'wrong project output' FROM "ProjectSources" p JOIN "GameReleases" r ON r."Id" = p."ReleaseId"
    WHERE p."GameId" <> r."GameId" OR p."OutputSha256" IS DISTINCT FROM r."Sha256"
  UNION ALL
  SELECT 'unbound preview' FROM "Gamelets" s WHERE s."ActiveRevisionId" IS NOT NULL AND NOT EXISTS (
    SELECT FROM "GameletRevisions" v JOIN "GameReleases" r ON r."Id" = v."ReleaseId"
    JOIN "ReleaseGamelets" d ON d."ReleaseId" = r."Id" AND d."Slug" = s."Slug"
    WHERE v."Id" = s."ActiveRevisionId" AND v."GameletId" = s."Id" AND r."GameId" = s."GameId"
      AND d."Mode" IS NOT NULL AND d."Sha256" = v."Sha256")
), totals AS (SELECT problem, count(*) AS n FROM issues GROUP BY problem)
SELECT count(*) > 0 AS blocked, coalesce(json_object_agg(problem,n)::text, '{}') AS issues FROM totals
\gset
\echo 'Cutover issues' :issues
ROLLBACK;
\if :blocked
  \echo 'Stopped. Keep the existing installation and resolve the discrepancies offline.'
  DO $$ BEGIN RAISE EXCEPTION 'Artifact cutover checks failed'; END $$;
\endif
