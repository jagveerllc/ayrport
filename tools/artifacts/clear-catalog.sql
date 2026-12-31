-- Starts the catalog over in the same database: removes every title with everything that hangs on it, deleted ones too.
-- What belongs to people and to the installation stays. There is no way back but a backup.
-- Stop the API and the workers, and run it as the role that owns the tables, before or after the new version's migrations:
--   psql -X -v confirm=empty -f tools/artifacts/clear-catalog.sql
-- Afterwards empty the storage: docs/artifact-api.md, "Start with an empty catalog".
\set ON_ERROR_STOP on
\if :{?confirm}
\else
  \set confirm ''
\endif
\if :{?sales}
\else
  \set sales ''
\endif
BEGIN;
SET LOCAL lock_timeout = '10s';
SET LOCAL search_path = pg_catalog, public;
SELECT set_config('ayrport.confirm', :'confirm', true) AS confirm, set_config('ayrport.sales', :'sales', true) AS sales \gset

-- Every table is in one of the two lists. ArtifactTests and AiCallDays came after 0.59.0.
CREATE TEMP TABLE clearing (name text PRIMARY KEY, cleared boolean NOT NULL, before bigint, after bigint) ON COMMIT DROP;
INSERT INTO clearing (cleared, name) SELECT true, unnest(ARRAY[
  'Games', 'GameReleases', 'ReleaseFiles', 'ReleaseRevisions', 'GameUploads', 'PendingWorks', 'ProcessingLeases', 'StudioCreations',
  'WorkDrafts', 'WorkDraftFiles', 'ProjectSources', 'ProjectSourceFiles', 'ArtifactTests',
  'WorkspaceAssets', 'WorkspaceBlobs', 'MediaAssetOrigins', 'AudioAssetOrigins',
  'GameMedia', 'GameMediaRenditions', 'AudioAssets', 'MediaJobs', 'RemixGrants', 'RemixCopies',
  'ReleaseGamelets', 'Gamelets', 'GameletRevisions', 'GameletLaunches', 'GameletCompletions', 'SeenCards',
  'GamePlayGrants', 'GameShareInvitations', 'GameLaunches',
  -- A player's settings are kept per title.
  'GameSaves', 'GameSaveMutations', 'GamePreferences', 'GameBoards', 'GameScores', 'GameAchievementUnlocks',
  'GameRooms', 'GameRoomPlayers', 'GameRoomMessages', 'GameSocketTickets',
  'GamePlays', 'GamePlayDays', 'GameDayPlayers', 'GameErrors', 'PlayerRecentGames', 'GameLikes', 'Bookmarks',
  'Exhibitions', 'SavedCollections', 'Jams', 'JamEntries', 'JamVotes',
  'GameComments', 'CommentLikes', 'DiscussionSettings', 'WithdrawnPostLimits', 'NotificationReads']);
INSERT INTO clearing (cleared, name) SELECT false, unnest(ARRAY[
  'AgentKeys', 'NamedPlayers', 'NotificationStates', 'Profiles', 'ProfileRelations', 'WorkspaceAddresses',
  'DeletedAccounts', 'FeedCursors', 'PlanEnds', 'RetentionPolicies', 'WorkspaceRetention', 'FeatureReceipts',
  -- Used allowances, and withdrawals that Accounts still has to get.
  'DownloadUsage', 'WorkspaceDeliveryUsage', 'UsageSettlements', 'MediaCharges', 'AiCallDays', 'ProviderReservations', 'CreatorWithdrawals',
  '__EFMigrationsHistory']);

CREATE FUNCTION pg_temp.rows_of(name text) RETURNS bigint LANGUAGE plpgsql AS $$
DECLARE
  found bigint;
BEGIN
  EXECUTE format('SELECT count(*) FROM public.%I', name) INTO found;
  RETURN found;
END $$;

DO $$
DECLARE
  found text;
BEGIN
  IF current_setting('ayrport.confirm') <> 'empty' THEN
    RAISE EXCEPTION 'This removes every title of the database %. Add -v confirm=empty.', current_database();
  END IF;
  SELECT string_agg(tablename, ', ' ORDER BY tablename) INTO found FROM pg_tables
    WHERE schemaname = 'public' AND tablename NOT IN (SELECT name FROM clearing);
  IF found IS NOT NULL THEN
    RAISE EXCEPTION 'Decide in clear-catalog.sql whether these tables are emptied: %', found;
  END IF;
  SELECT count(*) INTO found FROM "Games" WHERE "CreatorProduct" IS NOT NULL OR "CreatorSale" OR "CreatorTips";
  IF found <> '0' AND current_setting('ayrport.sales') <> 'settled' THEN
    RAISE EXCEPTION '% titles are or were for sale, and people may have bought them. End their listings and settle the purchases in Accounts, then add -v sales=settled.', found;
  END IF;

  DELETE FROM clearing WHERE name NOT IN (SELECT tablename FROM pg_tables WHERE schemaname = 'public');
  UPDATE clearing SET before = pg_temp.rows_of(name);
  -- Without CASCADE: it stops when a table that stays refers to one that goes.
  EXECUTE (SELECT 'TRUNCATE ' || string_agg(format('public.%I', name), ', ') FROM clearing WHERE cleared);
  UPDATE clearing SET after = pg_temp.rows_of(name);
END $$;

SELECT CASE WHEN cleared THEN 'emptied' ELSE 'kept' END AS "What", name AS "Table", before AS "Before", after AS "After"
FROM clearing ORDER BY cleared DESC, name;
COMMIT;
