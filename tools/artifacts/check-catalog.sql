-- Checks that the catalog in this database is whole, and prints fingerprints that compare two copies of it.
-- Run with psql -X -v ON_ERROR_STOP=1 -f tools/artifacts/check-catalog.sql. No titles, user IDs or source files are printed.
\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL TIME ZONE 'UTC';
SET LOCAL statement_timeout = '90s';
SET LOCAL search_path = pg_catalog, public;

-- Stable fingerprints compare snapshots across restores.
WITH fingerprints(part, row_hash) AS (
  -- Hash the complete row before aggregation so a restored digest field cannot
  -- conceal altered source, ownership, retention or preview metadata. No row leaves the server.
  SELECT 'title access', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "Works" r
  UNION ALL
  SELECT 'release', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "WorkReleases" r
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
  SELECT 'preview', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "Previews" r
  UNION ALL
  SELECT 'media ledger', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "MediaCharges" r
  UNION ALL
  SELECT 'media job', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "MediaJobs" r
  UNION ALL
  SELECT 'account erasure', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "DeletedAccounts" r
  UNION ALL
  SELECT 'play grant', sha256(convert_to(to_jsonb(r)::text, 'UTF8')) FROM "WorkPlayGrants" r
  UNION ALL
  SELECT 'schema', sha256(convert_to("MigrationId", 'UTF8')) FROM "__EFMigrationsHistory"
)
SELECT part, count(*) AS records,
       encode(sha256(string_agg(row_hash, ''::bytea ORDER BY row_hash)), 'hex') AS fingerprint
FROM fingerprints GROUP BY part ORDER BY part;

WITH issues AS (
  -- Deleting a version clears its contents. Its row still counts in the fingerprint, and a title can't have it in use.
  SELECT 'release without contents' AS problem FROM "WorkReleases" WHERE "IsValidated" AND
    ("ContentsJson"::jsonb ->> 'version') IS DISTINCT FROM "Version"
  UNION ALL
  SELECT 'unsupported draft' FROM "WorkDrafts" WHERE
    ("Content"::jsonb ->> 'kit') IS DISTINCT FROM 'artifact-v1'
  UNION ALL
  SELECT 'unsupported source' FROM "ProjectSources" WHERE
    "Compiler" NOT IN ('static-v1', 'godot-v1', 'web-v1')
  UNION ALL
  SELECT 'unfinished upload' FROM "WorkUploads" WHERE "Status" IN ('Pending', 'Processing')
  UNION ALL
  SELECT 'missing or invalid release' FROM "Works" g WHERE g."ActiveReleaseId" IS NOT NULL AND
    NOT EXISTS (SELECT FROM "WorkReleases" r WHERE r."Id" = g."ActiveReleaseId"
      AND r."WorkId" = g."Id" AND r."IsValidated")
  UNION ALL
  SELECT 'missing entry' FROM "WorkReleases" r WHERE r."IsValidated" AND NOT EXISTS (
    SELECT FROM "ReleaseFiles" f WHERE f."ReleaseId" = r."Id" AND f."Bytes" > 0
      AND f."Path" = regexp_replace(r."ContentsJson"::jsonb ->> 'entry', '[?#].*', ''))
  UNION ALL
  SELECT 'wrong project output' FROM "ProjectSources" p JOIN "WorkReleases" r ON r."Id" = p."ReleaseId"
    WHERE p."WorkId" <> r."WorkId" OR p."OutputSha256" IS DISTINCT FROM r."Sha256"
  UNION ALL
  -- A preview that the version in use doesn't have any more keeps its row, for the challenges that people won.
  SELECT 'missing preview' FROM "Works" w JOIN "WorkReleases" r ON r."Id" = w."ActiveReleaseId"
    CROSS JOIN jsonb_array_elements(coalesce(r."ContentsJson"::jsonb -> 'previews', '[]')) d
    WHERE NOT EXISTS (SELECT FROM "Previews" p WHERE p."WorkId" = w."Id" AND p."Name" = d ->> 'id'
      AND p."ReleaseId" = r."Id" AND p."Mode" = d ->> 'mode')
), totals AS (SELECT problem, count(*) AS n FROM issues GROUP BY problem)
SELECT count(*) > 0 AS blocked, coalesce(json_object_agg(problem,n)::text, '{}') AS issues FROM totals
\gset
\echo 'Catalog issues' :issues
ROLLBACK;
\if :blocked
  \echo 'Stopped. Resolve these offline.'
  DO $$ BEGIN RAISE EXCEPTION 'The catalog is not whole'; END $$;
\endif
