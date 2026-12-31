-- Aggregate operator diagnostics. Use a monitoring role on a replica or the primary.
-- Optional: psql -v installation_micros=... -v fail_on_alert=1 -f tools/artifacts/operations.sql
\set ON_ERROR_STOP on
\if :{?installation_micros}
\else
  \set installation_micros 0
\endif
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
  FROM "GameUploads"
), media AS (
  SELECT count(*) FILTER (WHERE "State" IN ('reserved','running','checking')) AS queue,
         count(*) FILTER (WHERE "State" IN ('reserved','running','checking','ready','accepted')
           AND "ExpiresAt" < now() - interval '15 minutes') AS stale
  FROM "MediaJobs"
), spend AS (
  SELECT "CostMicros" AS micros, "Unconfirmed" AS uncertain, "Started" AS started, "Lease" AS ends
  FROM "ProviderReservations"
  UNION ALL
  SELECT "CostMicros","Unconfirmed","CreatedAt","Until" FROM "MediaCharges"
), charges AS (
  SELECT coalesce(sum(micros) FILTER (WHERE started >= current_date OR ends > now()), 0) AS charged_or_reserved,
         coalesce(sum(micros) FILTER (WHERE uncertain), 0) AS unresolved,
         count(*) FILTER (WHERE uncertain AND started < now() - interval '24 hours') AS overdue
  FROM spend
), delivery AS (
  SELECT count(*) AS plays, count(*) FILTER (WHERE "Errors" > 0) AS with_error,
         percentile_disc(0.95) WITHIN GROUP (ORDER BY "LoadMilliseconds") AS p95_load_ms
  FROM "GamePlays" WHERE "Day" >= current_date - 1
), launch AS (
  SELECT count(*) AS issued, count(*) FILTER (WHERE "RedeemedAt" IS NOT NULL AND "ServedAt" IS NULL
         AND NOT EXISTS (SELECT 1 FROM "GamePlays" p WHERE p."LaunchId" = "GameLaunches"."Id")
         AND "TicketExpiresAt" < now()) AS incomplete
  FROM "GameLaunches" WHERE NOT "Preview" AND "TicketExpiresAt" >= now() - interval '1 hour'
), storage AS (
  SELECT (SELECT coalesce(sum("Bytes"),0) FROM "ReleaseFiles") AS release_bytes,
         (SELECT coalesce(sum("Bytes"),0) FROM "ProjectSources") AS source_bytes,
         (SELECT coalesce(sum("Bytes"),0) FROM "WorkDraftFiles" WHERE "Stored") AS asset_bytes,
         (SELECT count(*) FROM "ArtifactTests" WHERE "ExpiresAt" < now() - interval '24 hours') AS expired_tests
)
SELECT b.queue AS builds_waiting,b.stuck,b.failures,b.ready,m.queue AS media_waiting,m.stale,
       c.charged_or_reserved AS usd_micros_today,c.unresolved AS uncertain_usd_micros,c.overdue,
       d.plays,d.with_error,d.p95_load_ms,l.issued,l.incomplete,s.release_bytes,s.source_bytes,s.asset_bytes,
       s.expired_tests, b.stuck > 0 OR b.failures >= 3 OR m.stale > 0 OR c.overdue > 0 OR
       (:'installation_micros'::numeric > 0 AND c.charged_or_reserved >= 0.8 * :'installation_micros'::numeric) OR
       (d.plays >= 20 AND d.with_error >= 0.05 * d.plays) OR l.incomplete >= 3 OR s.expired_tests > 0 AS alert
FROM builds b, media m, charges c, delivery d, launch l, storage s
\gset
\echo 'Builds waiting' :builds_waiting 'older than 15m' :stuck 'failed / ready in hour' :failures / :ready
\echo 'Media waiting' :media_waiting 'stale' :stale
\echo 'Charged or reserved USD micros today' :usd_micros_today 'unconfirmed (all)' :uncertain_usd_micros 'overdue' :overdue
\echo 'Plays / with errors today and yesterday' :plays / :with_error
\if :{?p95_load_ms}
  \echo 'p95 load ms' :p95_load_ms
\endif
\echo 'Recent launch tickets / redeemed without a recorded serve after expiry' :issued / :incomplete
\echo 'Bytes for releases / source / draft assets' :release_bytes / :source_bytes / :asset_bytes
\echo 'Test leases expired over a day ago' :expired_tests
\echo 'Alert' :alert
ROLLBACK;
\if :fail_on_alert
  \if :alert
    DO $$ BEGIN RAISE EXCEPTION 'Review the Ayrport diagnostics before proceeding'; END $$;
  \endif
\endif
