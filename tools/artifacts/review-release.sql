-- Offline read-only review for one approved operator. Inputs come from the pending listing.
-- stdout is a private inventory for verify-storage.py. Redirect it to a restricted file.
\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL statement_timeout = '30s';
SET LOCAL search_path = pg_catalog, public;
SELECT r."Id" AS reviewed, r."Sha256" AS archive, r."StorageKey" AS prefix
FROM "Games" g JOIN "GameReleases" r ON r."GameId" = g."Id"
WHERE 'title-' || replace(g."Id"::text, '-', '') = :'resource' AND g."CreatorProduct" = :'product'
  AND g."WorkspaceId" = :'workspace' AND r."Id"::text = :'version'
  AND g."Kind" = 'game' AND g."CreatorSale" AND g."Audience" = 'Public'
  AND g."FirstPublishedAt" IS NOT NULL
  AND g."HiddenAt" IS NULL AND g."RetiredAt" IS NULL AND r."IsValidated"
  AND r."ArtifactJson"::jsonb ->> 'schemaVersion' = '3'
  AND r."Sha256" ~ '^[a-f0-9]{64}$' AND r."StorageKey" ~ '^releases/[a-f0-9]{32}$'
  AND (SELECT count(*) FROM "ReleaseFiles" f WHERE f."ReleaseId" = r."Id" AND
       f."Path" IN ('index.html','ayrport-game.json') AND f."Bytes" > 0) = 2
\gset
\warn 'Review only release' :reviewed 'archive SHA-256' :archive 'under' :prefix
COPY (
  SELECT r."StorageKey", f."Path", f."Bytes", f."Sha256"
  FROM "GameReleases" r JOIN "ReleaseFiles" f ON r."Id" = f."ReleaseId"
  WHERE r."Id" = :'reviewed'::uuid
  ORDER BY f."Path"
) TO STDOUT WITH CSV;
ROLLBACK;
