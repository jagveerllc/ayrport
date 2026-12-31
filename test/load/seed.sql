-- A realistic public catalog for the load tests (test/load/README.md): :works public works (2,000 by default) spread
-- over 200 Team workspaces (load_teams, which `run.mjs --teams` prints), each published, with an active
-- validated release of five files, and a ready logo and screenshot with their renditions (rows only: the load tests
-- read the catalog and details, not image bytes). Ids derive from md5, so the tool can name works without asking. Run
-- it again and it changes nothing.
--
--   docker compose ... exec -T postgres psql -U ayrport -d ayrport -v works=2000 < test/load/seed.sql
\set ON_ERROR_STOP on
\if :{?works}
\else
\set works 2000
\endif
BEGIN;

CREATE TEMP TABLE load_works ON COMMIT DROP AS
SELECT g.n,
       md5('load-work-' || g.n)::uuid AS work,
       md5('load-release-' || g.n)::uuid AS release,
       md5('load-logo-' || g.n)::uuid AS logo,
       md5('load-shot-' || g.n)::uuid AS shot,
       encode(sha256(convert_to('load-release-' || g.n, 'UTF8')), 'hex') AS sha,
       load_teams.id AS workspace
FROM generate_series(1, :works) AS g(n)
JOIN load_teams ON load_teams.n = 1 + (g.n - 1) % 200;

INSERT INTO "Works" ("Id", "WorkspaceId", "Slug", "Title", "LiveTitle", "Description", "LiveDescription", "Audience",
                     "IsPublished", "IsFeatured", "MobileFriendly", "LiveMobileFriendly", "ActiveReleaseId", "CreatedAt", "UpdatedAt",
                     "FirstPublishedAt", "PublishedAt")
SELECT work, workspace, 'load-work-' || n, 'Load game ' || n, 'Load game ' || n, text, text, 'Public',
       true, false, true, true, release, now() - interval '300 days', updated, updated, updated
FROM load_works,
     LATERAL (SELECT 'A game seeded for the catalog load test, number ' || n || '. ' || repeat('It has a longer description. ', 8) AS text,
                     now() - n * interval '1 minute' AS updated) AS made
ON CONFLICT DO NOTHING;

-- A public work is listed together with the Team that made it.
INSERT INTO "Profiles" ("Id", "Kind", "Handle", "OldHandles", "Name", "Links", "Hidden")
SELECT DISTINCT workspace, 'team', replace(workspace, 'ws_load_', 'load-studio-'), '{}'::text[],
       replace(workspace, 'ws_load_', 'Load studio '), '{}'::text[], false
FROM load_works
ON CONFLICT DO NOTHING;

INSERT INTO "WorkReleases" ("Id", "WorkId", "Sha256", "StorageKey", "IsValidated", "CreatedAt", "ValidatedAt", "ArtifactJson")
SELECT release, work, sha, 'releases/' || replace(release::text, '-', ''), true,
       now() - interval '300 days', now() - interval '300 days',
       '{"schemaVersion":3,"runtime":"web","entrypoint":"index.html","action":"play","categories":["game"],"capabilities":[],"routes":[],"previews":[]}'
FROM load_works
ON CONFLICT DO NOTHING;

INSERT INTO "ReleaseFiles" ("ReleaseId", "Path", "Bytes", "Sha256")
SELECT release, path, bytes, encode(sha256(convert_to(release::text || path, 'UTF8')), 'hex')
FROM load_works,
     (VALUES ('index.html', 2048), ('ayrport-game.json', 64), ('game.mjs', 40960), ('style.css', 4096),
             ('ayrport.v2.js', 12288)) AS files(path, bytes)
ON CONFLICT DO NOTHING;

INSERT INTO "WorkMedia" ("Id", "WorkId", "Kind", "Position", "AltText", "Caption", "Status", "SourceFormat",
                         "SourceWidth", "SourceHeight", "SourceBytes", "SourceSha256", "CreatedBySubject",
                         "CreatedAt", "ProcessedAt", "IsLive", "LiveKind", "LivePosition", "LiveAltText", "LiveCaption")
SELECT id, work, kind, 0, alt, caption, 'Ready', 'Png', width, height, 200000,
       encode(sha256(convert_to(id::text, 'UTF8')), 'hex'), 'load-publisher',
       now() - interval '300 days', now() - interval '300 days', true, kind, 0, alt, caption
FROM (SELECT logo AS id, work, 'Logo' AS kind, 'The logo of load game ' || n AS alt, NULL AS caption,
             512 AS width, 512 AS height FROM load_works
      UNION ALL
      SELECT shot, work, 'Screenshot', 'A screenshot of load game ' || n, 'Level ' || n, 1920, 1080
      FROM load_works) AS media
ON CONFLICT DO NOTHING;

INSERT INTO "WorkMediaRenditions" ("MediaId", "Name", "Width", "Height", "Bytes", "Sha256")
SELECT media.id, r.name, r.width, r.height, r.bytes, encode(sha256(convert_to(media.id::text || r.name, 'UTF8')), 'hex')
FROM (SELECT logo AS id, true AS is_logo FROM load_works UNION ALL SELECT shot, false FROM load_works) AS media,
     (VALUES ('full', 512, 512, 40000, true), ('full', 1920, 1080, 180000, false),
             ('preview', 960, 540, 60000, false), ('thumb', 480, 270, 20000, false)) AS r(name, width, height, bytes, logo)
WHERE r.logo = media.is_logo
ON CONFLICT DO NOTHING;

COMMIT;
ANALYZE;
SELECT count(*) AS public_works FROM "Works" WHERE "IsPublished" AND "Audience" = 'Public' AND "RetiredAt" IS NULL;
