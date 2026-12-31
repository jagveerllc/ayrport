-- A realistic public catalog for the load tests (test/load/README.md): :works public works (2,000 by default) spread
-- over 200 Team workspaces (load_teams, which `run.mjs --teams` prints), each published, with an active
-- validated release of four files, and a ready cover and screenshot with their renditions (rows only: the load tests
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
       md5('load-cover-' || g.n)::uuid AS cover,
       md5('load-shot-' || g.n)::uuid AS shot,
       encode(sha256(convert_to('load-release-' || g.n, 'UTF8')), 'hex') AS sha,
       load_teams.id AS workspace
FROM generate_series(1, :works) AS g(n)
JOIN load_teams ON load_teams.n = 1 + (g.n - 1) % 200;

INSERT INTO "Works" ("Id", "WorkspaceId", "Slug", "FileId", "Title", "Description", "Language", "Creators", "Action", "Categories", "Tags",
                     "ContentAudience", "ContentNotes", "Layout", "Inputs", "CoverSha256", "CoverAlt", "Names", "Labels", "SupportUrl",
                     "Audience", "IsPublished", "IsFeatured", "Download", "CreatorSale", "CreatorTips", "CreatorPrice", "MetadataRevision",
                     "ActiveReleaseId", "CreatedAt", "UpdatedAt", "FirstPublishedAt", "PublishedAt")
SELECT work, workspace, 'load-work-' || n, md5('load-file-' || n)::uuid, 'Load game ' || n, text, 'en', '{Load studio}', 'play', '{game}', '{}',
       'everyone', '{}', 'any', '{keyboard,mouse,touch}', encode(sha256(convert_to(cover::text, 'UTF8')), 'hex'), 'The cover of load game ' || n,
       'Load game ' || n || E'\ngame\nLoad studio\nkeyboard\nmouse\ntouch', '{}', '', 'Public', true, false, false, false, false, 0, 1,
       release, now() - interval '300 days', updated, updated, updated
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

INSERT INTO "WorkReleases" ("Id", "WorkId", "Version", "Fingerprint", "Sha256", "CoverSha256", "PackageBytes", "SourceBytes", "StorageKey",
                            "IsValidated", "CreatedAt", "ContentsJson")
SELECT release, work, '1.0.0', sha, sha, encode(sha256(convert_to(cover::text, 'UTF8')), 'hex'), 260000, 0,
       'releases/' || replace(release::text, '-', ''), true, now() - interval '300 days',
       json_build_object('format', '0.9', 'id', md5('load-file-' || n)::uuid, 'version', '1.0.0', 'title', 'Load game ' || n,
         'description', 'A game seeded for the catalog load test.', 'language', 'en',
         'creators', json_build_array(json_build_object('name', 'Load studio')),
         'cover', json_build_object('file', 'media/cover.png', 'alt', 'The cover of load game ' || n), 'entry', 'index.html',
         'action', 'play', 'categories', json_build_array('game'),
         'content', json_build_object('audience', 'everyone', 'notes', json_build_array()),
         'accessibility', json_build_object('features', json_build_array('none'), 'hazards', json_build_array('none'),
           'controls', json_build_array('fullKeyboardControl', 'fullMouseControl', 'fullTouchControl')))::text
FROM load_works
ON CONFLICT DO NOTHING;

INSERT INTO "ReleaseFiles" ("ReleaseId", "Path", "Bytes", "Sha256", "Type", "IsOpen")
SELECT release, path, bytes, encode(sha256(convert_to(release::text || path, 'UTF8')), 'hex'), type, false
FROM load_works,
     (VALUES ('index.html', 2048, 'text/html'), ('game.mjs', 40960, 'text/javascript'), ('style.css', 4096, 'text/css'),
             ('media/cover.png', 200000, 'image/png')) AS files(path, bytes, type)
ON CONFLICT DO NOTHING;

INSERT INTO "WorkMedia" ("Id", "WorkId", "Kind", "Position", "AltText", "Caption", "Status", "SourceFormat",
                         "SourceWidth", "SourceHeight", "SourceBytes", "SourceSha256", "CreatedBySubject", "CreatedAt", "ProcessedAt")
SELECT id, work, kind, 0, alt, caption, 'Ready', 'Png', 1920, 1080, 200000,
       encode(sha256(convert_to(id::text, 'UTF8')), 'hex'), 'load-publisher',
       now() - interval '300 days', now() - interval '300 days'
FROM (SELECT cover AS id, work, 'Cover' AS kind, '' AS alt, NULL AS caption FROM load_works
      UNION ALL
      SELECT shot, work, 'Screenshot', 'A screenshot of load game ' || n, 'Level ' || n FROM load_works) AS media
ON CONFLICT DO NOTHING;

INSERT INTO "WorkMediaRenditions" ("MediaId", "Name", "Width", "Height", "Bytes", "Sha256")
SELECT media.id, r.name, r.width, r.height, r.bytes, encode(sha256(convert_to(media.id::text || r.name, 'UTF8')), 'hex')
FROM (SELECT cover AS id FROM load_works UNION ALL SELECT shot FROM load_works) AS media,
     (VALUES ('full', 1920, 1080, 180000), ('preview', 960, 540, 60000), ('thumb', 480, 270, 20000)) AS r(name, width, height, bytes)
ON CONFLICT DO NOTHING;

COMMIT;
ANALYZE;
SELECT count(*) AS public_works FROM "Works" WHERE "IsPublished" AND "Audience" = 'Public' AND "RetiredAt" IS NULL;
