-- PostgreSQL: run against the affected production database in pgAdmin Query Tool.
-- Read only. Four result sets. No credentials or payloads are selected.
BEGIN TRANSACTION READ ONLY;
SET LOCAL statement_timeout = '60s';

-- 1. Confirm the database/server and its clock.
SELECT current_database() AS database_name, inet_server_addr() AS server_address,
       CURRENT_TIMESTAMP AS server_time, current_setting('TimeZone') AS timezone;

-- 2. Negative raw samples over the last 30 Bangkok calendar days.
SELECT "ProcessType", "MachineId", "MachineName",
       ("ResultAt" AT TIME ZONE 'Asia/Bangkok')::date AS production_day,
       COUNT(*) AS negative_samples,
       MIN("CycleTimeSeconds") AS lowest_seconds,
       MAX("CycleTimeSeconds") AS highest_negative_seconds
FROM production_result_events
WHERE "ResultAt" >= ((CURRENT_TIMESTAMP AT TIME ZONE 'Asia/Bangkok')::date - 29) AT TIME ZONE 'Asia/Bangkok'
  AND "ResultAt" <= CURRENT_TIMESTAMP
  AND "CycleTimeSeconds" < 0
GROUP BY "ProcessType", "MachineId", "MachineName", production_day
ORDER BY production_day DESC, "ProcessType", "MachineId";

-- 3. Invalid hourly totals. A positive total can still contain negative samples;
-- therefore no rows here does not prove the hourly summaries are correct.
SELECT "BucketStart", "ProcessType", "MachineId", "WorkOrder",
       "CycleTimeTotalSeconds", "CycleTimeSamples"
FROM production_hourly_summaries
WHERE "BucketStart" >= ((CURRENT_TIMESTAMP AT TIME ZONE 'Asia/Bangkok')::date - 29) AT TIME ZONE 'Asia/Bangkok'
  AND ("CycleTimeTotalSeconds" < 0 OR "CycleTimeSamples" < 0)
ORDER BY "BucketStart" DESC
LIMIT 200;

-- 4. Invalid archived daily totals. Raw records may have been deleted by retention;
-- never rebuild an archived total from incomplete remaining raw records.
SELECT "ProductionDate", "ProcessType", "MachineId", "WorkOrder",
       "CycleTimeTotalSeconds", "CycleTimeSamples"
FROM production_daily_summaries
WHERE "ProductionDate" >= (CURRENT_TIMESTAMP AT TIME ZONE 'Asia/Bangkok')::date - 29
  AND ("CycleTimeTotalSeconds" < 0 OR "CycleTimeSamples" < 0)
ORDER BY "ProductionDate" DESC
LIMIT 200;

ROLLBACK;
