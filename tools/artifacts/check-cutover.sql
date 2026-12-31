-- Run with psql -X -v ON_ERROR_STOP=1 -f tools/artifacts/check-cutover.sql.
-- This is a gate, not a converter. No titles, user IDs or source files are printed.
\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL TIME ZONE 'UTC';
SET LOCAL statement_timeout = '90s';
SET LOCAL search_path = pg_catalog, public;

-- Stable fingerprints compare snapshots across migrations or restores.
WITH fingerprints(part, row_hash) AS (
  SELECT 'title access', sha256(convert_to(json_build_array(
    "Id", "WorkspaceId", "Audience", "HiddenAt", "RetiredAt", "IsPublished", "MetadataRevision",
    "LiveMetadataRevision", "Suitability", "LiveSuitability",
    "ActiveReleaseId", "CreatorProduct", "CreatorPrice", "CreatorSale", "CreatorTips")::text, 'UTF8'))
  FROM "Games"
  UNION ALL
  SELECT 'release', sha256(convert_to(json_build_array(
    "Id", "GameId", "Sha256", "IsValidated", "ArtifactJson")::text, 'UTF8')) FROM "GameReleases"
  UNION ALL
  SELECT 'release file', sha256(convert_to(json_build_array(
    "ReleaseId", "Path", "Bytes", "Sha256")::text, 'UTF8')) FROM "ReleaseFiles"
  UNION ALL
  SELECT 'project', sha256(convert_to(json_build_array(
    "Id", "GameId", "InputSha256", "OutputSha256", "Compiler", "ReleaseId", "BaseReleaseId",
    "Revision", "ReleaseRevision", "Content", "Bytes", "ExpiresAt")::text, 'UTF8')) FROM "ProjectSources"
  UNION ALL
  SELECT 'project file link', sha256(convert_to(json_build_array(
    "SourceId", "FileId")::text, 'UTF8')) FROM "ProjectSourceFiles"
  UNION ALL
  SELECT 'draft', sha256(convert_to(json_build_array(
    "GameId", "Revision", "ReleaseId", "ReleaseRevision", "Content", "Bytes")::text, 'UTF8')) FROM "WorkDrafts"
  UNION ALL
  SELECT 'preview', sha256(convert_to(json_build_array(
    "Id", "GameId", "Slug", "RetiredAt", "ActiveRevisionId")::text, 'UTF8')) FROM "Gamelets"
  UNION ALL
  SELECT 'draft file', sha256(convert_to(json_build_array(
    "Id", "GameId", "Sha256", "Stored", "Bytes", "ExpiresAt")::text, 'UTF8')) FROM "WorkDraftFiles"
  UNION ALL
  SELECT 'preview revision', sha256(convert_to(json_build_array(
    "Id", "GameletId", "ReleaseId", "Sha256", "DurationSeconds", "AchievementId")::text, 'UTF8')) FROM "GameletRevisions"
  UNION ALL
  SELECT 'media ledger', sha256(convert_to(json_build_array(
    "Id", "Request", "CostMicros", "Unconfirmed", "Until")::text, 'UTF8')) FROM "MediaCharges"
  UNION ALL
  SELECT 'media job', sha256(convert_to(json_build_array(
    "Id", "State", "Operation", "Dispatched", "LeaseUntil", "CandidateSha256", "AcceptedAt")::text, 'UTF8')) FROM "MediaJobs"
  UNION ALL
  SELECT 'provider ledger', sha256(convert_to(json_build_array(
    "Receipt", "Tokens", "CostMicros", "Unconfirmed", "Lease")::text, 'UTF8')) FROM "ProviderReservations"
  UNION ALL
  SELECT 'account erasure', sha256(convert_to(json_build_array(
    "EventId", "Subject", "DeletedAt", "ErasedAt")::text, 'UTF8')) FROM "DeletedAccounts"
  UNION ALL
  SELECT 'play grant', sha256(convert_to(json_build_array(
    "Id", "GameId", "Subject", "Email", "ExpiresAt")::text, 'UTF8')) FROM "GamePlayGrants"
  UNION ALL
  SELECT 'schema', sha256(convert_to("MigrationId", 'UTF8')) FROM "__EFMigrationsHistory"
)
SELECT part, count(*) AS records,
       encode(sha256(string_agg(row_hash, ''::bytea ORDER BY row_hash)), 'hex') AS fingerprint
FROM fingerprints GROUP BY part ORDER BY part;

WITH issues AS (
  SELECT 'unsupported title' AS problem FROM "Games" WHERE "Kind" <> 'game'
  UNION ALL
  SELECT 'unsupported release' FROM "GameReleases" WHERE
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
    WHERE p."GameId" <> r."GameId" OR p."OutputSha256" <> r."Sha256"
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
