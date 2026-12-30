-- Run with psql -X -v ON_ERROR_STOP=1 -v job_id=UUID -v cost_micros=INTEGER -f reconcile-media-charge.sql
-- Only after the gateway has confirmed its FINAL charge for this exact ID. See docs/media-reconciliation.md.
BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '15s';
SET LOCAL search_path = pg_catalog, public, pg_temp;
SELECT set_config('ayrport.media_job_id', :'job_id', true),
       set_config('ayrport.media_cost', :'cost_micros', true);
SELECT pg_advisory_xact_lock(hashtextextended('ayrport:media-spend', 0));
DO $reconcile$
DECLARE
    job_id uuid := current_setting('ayrport.media_job_id')::uuid;
    actual bigint := current_setting('ayrport.media_cost')::bigint;
    charge "MediaCharges"%ROWTYPE;
BEGIN
    SELECT * INTO STRICT charge FROM "MediaCharges" WHERE "Id" = job_id FOR UPDATE;
    IF NOT charge."Unconfirmed" THEN
        IF charge."Until" IS NULL AND charge."CostMicros" = actual THEN
            RAISE NOTICE 'Already settled at this amount';
            RETURN;
        END IF;
        RAISE EXCEPTION 'The charge is not pending or has a different confirmed amount';
    END IF;
    IF charge."Until" IS NULL OR charge."Until" >= clock_timestamp() THEN
        RAISE EXCEPTION 'The dispatch lease must have expired';
    END IF;
    IF actual IS NULL OR actual < 0 OR actual > charge."CostMicros" THEN
        RAISE EXCEPTION 'The confirmed amount is outside the reservation';
    END IF;
    UPDATE "MediaCharges" SET "CostMicros" = actual, "Unconfirmed" = false, "Until" = NULL
        WHERE "Id" = job_id;
END;
$reconcile$;
COMMIT;
