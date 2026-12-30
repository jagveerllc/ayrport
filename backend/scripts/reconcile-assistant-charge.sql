-- Only after the proxy confirms its final charge. See docs/media-reconciliation.md.
\set ON_ERROR_STOP on
BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '15s';
SET LOCAL search_path = pg_catalog, public, pg_temp;
SELECT set_config('ayrport.assistant_run', :'run_id', true),
       set_config('ayrport.assistant_cost', :'cost_micros', true);
SELECT pg_advisory_xact_lock(hashtextextended('ayrport:media-spend', 0));
DO $reconcile$
DECLARE
    run_id uuid := current_setting('ayrport.assistant_run')::uuid;
    actual bigint := current_setting('ayrport.assistant_cost')::bigint;
    charge "ProviderReservations"%ROWTYPE;
BEGIN
    -- STRICT also fails closed if more than one receipt matches the opaque proxy ID.
    SELECT * INTO STRICT charge FROM "ProviderReservations"
    WHERE left("Receipt", 32) = replace(run_id::text, '-', '') FOR UPDATE;
    IF charge."Started" + interval '1 minute' >= clock_timestamp() OR charge."Lease" >= clock_timestamp() THEN
        RAISE EXCEPTION 'Wait for the broker deadline before reconciliation';
    END IF;
    IF actual IS NULL OR actual < 0 OR actual > charge."CostMicros" THEN
        RAISE EXCEPTION 'Amount outside the reservation. Suspend the provider and investigate.';
    END IF;
    IF NOT charge."Unconfirmed" AND actual <> charge."CostMicros" THEN
        RAISE EXCEPTION 'Already settled at a different amount';
    END IF;
    UPDATE "ProviderReservations" SET "CostMicros" = actual, "Lease" = NULL, "Unconfirmed" = FALSE
    WHERE "Receipt" = charge."Receipt";
END
$reconcile$;
COMMIT;
