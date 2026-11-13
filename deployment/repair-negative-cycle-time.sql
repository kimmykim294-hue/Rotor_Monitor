-- PostgreSQL / pgAdmin. Take a database backup and briefly stop API ingestion
-- and retention workers before running. Run the WHOLE file, not a selection.
-- Default is a preview: ROLLBACK undoes all changes. Review the final result,
-- then replace the final ROLLBACK with COMMIT and run the whole file again.
BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '60s';
LOCK TABLE production_result_events, production_hourly_summaries,
           production_daily_summaries IN SHARE ROW EXCLUSIVE MODE;

CREATE TEMP TABLE cycle_repair ON COMMIT DROP AS
WITH affected AS (
 SELECT DISTINCT date_trunc('hour', "ResultAt", 'Asia/Bangkok') AS bucket,
        "MachineId", "WorkOrder", "ProcessType", "OperationCode"
 FROM production_result_events WHERE "CycleTimeSeconds" < 0
)
SELECT a.*, h."Id" AS summary_id,
       h."CycleTimeTotalSeconds" AS old_total, h."CycleTimeSamples" AS old_samples,
       SUM(e."CycleTimeSeconds") AS raw_total,
       COUNT(e."CycleTimeSeconds") AS raw_samples,
       COALESCE(SUM(e."CycleTimeSeconds") FILTER (WHERE e."CycleTimeSeconds" >= 0), 0) AS new_total,
       COUNT(*) FILTER (WHERE e."CycleTimeSeconds" >= 0) AS new_samples
FROM affected a
LEFT JOIN production_hourly_summaries h
 ON h."BucketStart" = a.bucket AND h."MachineId" = a."MachineId"
 AND h."WorkOrder" = a."WorkOrder" AND h."ProcessType" = a."ProcessType"
 AND h."OperationCode" = a."OperationCode"
JOIN production_result_events e
 ON e."ResultAt" >= a.bucket AND e."ResultAt" < a.bucket + INTERVAL '1 hour'
 AND e."MachineId" = a."MachineId" AND e."WorkOrder" = a."WorkOrder"
 AND e."ProcessType" = a."ProcessType" AND e."OperationCode" = a."OperationCode"
GROUP BY a.bucket,a."MachineId",a."WorkOrder",a."ProcessType",a."OperationCode",
         h."Id",h."CycleTimeTotalSeconds",h."CycleTimeSamples";

DO $$
BEGIN
 IF EXISTS (SELECT 1 FROM cycle_repair
            WHERE summary_id IS NULL OR old_total IS DISTINCT FROM raw_total
               OR old_samples IS DISTINCT FROM raw_samples) THEN
   RAISE EXCEPTION 'STOP: raw samples do not exactly match hourly summaries. No repair applied.';
 END IF;
 IF EXISTS (
   SELECT 1 FROM cycle_repair c JOIN production_daily_summaries d
    ON d."ProductionDate" = (c.bucket AT TIME ZONE 'Asia/Bangkok')::date
    AND d."MachineId" = c."MachineId" AND d."WorkOrder" = c."WorkOrder"
    AND d."ProcessType" = c."ProcessType" AND d."OperationCode" = c."OperationCode"
 ) THEN
   RAISE EXCEPTION 'STOP: affected data also exists in archived daily summaries. Separate repair required.';
 END IF;
END $$;

UPDATE production_hourly_summaries h
SET "CycleTimeTotalSeconds" = c.new_total,
    "CycleTimeSamples" = c.new_samples, "UpdatedAt" = CURRENT_TIMESTAMP
FROM cycle_repair c WHERE h."Id" = c.summary_id;

-- Preserve production attempts, PASS/FAIL and timestamps; discard only invalid
-- duration measurements. Back up the DB first to retain the original values.
UPDATE production_result_events SET "CycleTimeSeconds" = NULL
WHERE "CycleTimeSeconds" < 0;

-- Expected: two affected groups based on the supplied screenshots.
SELECT bucket, "MachineId", "ProcessType", old_total, old_samples,
       new_total, new_samples
FROM cycle_repair ORDER BY bucket;
ROLLBACK;
