-- Aggregate operator diagnostics. Use a monitoring role on a replica or the primary.
-- Optional: psql -v fail_on_alert=1 -f tools/artifacts/operations.sql
\set ON_ERROR_STOP on
\if :{?fail_on_alert}
\else
  \set fail_on_alert 0
\endif
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL TIME ZONE 'UTC';
SET LOCAL statement_timeout = '45s';
SET LOCAL search_path = pg_catalog, public;

WITH builds AS (
  SELECT count(*) FILTER (WHERE "Status" IN ('Pending','Processing')) AS queue,
         count(*) FILTER (WHERE "Status" IN ('Pending','Processing')
           AND "CreatedAt" < now() - interval '15 minutes') AS stuck,
         count(*) FILTER (WHERE "Status" = 'Failed' AND "FinishedAt" >= now() - interval '1 hour') AS failures,
         count(*) FILTER (WHERE "Status" = 'Ready' AND "FinishedAt" >= now() - interval '1 hour') AS ready
  FROM "WorkUploads"
), delivery AS (
  SELECT count(*) AS plays, count(*) FILTER (WHERE "Errors" > 0) AS with_error,
         count(*) FILTER (WHERE "LoadMilliseconds" IS NULL) AS never_loaded,
         percentile_disc(0.95) WITHIN GROUP (ORDER BY "LoadMilliseconds") AS p95_load_ms
  FROM "WorkPlays" WHERE "Day" >= current_date - 1
), storage AS (
  SELECT (SELECT coalesce(sum("Bytes"),0) FROM "ReleaseFiles") AS release_bytes,
         (SELECT coalesce(sum("PackageBytes"),0) FROM "WorkReleases") AS package_bytes,
         (SELECT coalesce(sum("Bytes"),0) FROM "WorkDraftFiles" WHERE "Stored") AS asset_bytes,
         (SELECT count(*) FROM "ArtifactTests" WHERE "ExpiresAt" < now() - interval '24 hours') AS expired_tests
)
SELECT b.queue AS builds_waiting,b.stuck,b.failures,b.ready,
       d.plays,d.with_error,d.never_loaded,d.p95_load_ms,s.release_bytes,s.package_bytes,s.asset_bytes,
       s.expired_tests, b.stuck > 0 OR b.failures >= 3 OR
       (d.plays >= 20 AND (d.with_error >= 0.05 * d.plays OR d.never_loaded >= 0.2 * d.plays)) OR s.expired_tests > 0 AS alert
FROM builds b, delivery d, storage s
\gset
\echo 'Builds waiting' :builds_waiting 'older than 15m' :stuck 'failed / ready in hour' :failures / :ready
\echo 'Plays / with errors / never loaded today and yesterday' :plays / :with_error / :never_loaded
\if :{?p95_load_ms}
  \echo 'p95 load ms' :p95_load_ms
\endif
\echo 'Bytes for release files / .ayr files / draft assets' :release_bytes / :package_bytes / :asset_bytes
\echo 'Test leases expired over a day ago' :expired_tests
\echo 'Alert' :alert
ROLLBACK;
\if :fail_on_alert
  \if :alert
    DO $$ BEGIN RAISE EXCEPTION 'Review the Ayrport diagnostics before proceeding'; END $$;
  \endif
\endif
