-- Read-only inspection. Does not change production data.
BEGIN READ ONLY;
SELECT "ProcessType", count(*) AS records,
       count(*) FILTER (WHERE "CycleTimeSeconds" < 0) AS negative_records,
       min("CycleTimeSeconds") AS minimum_seconds,
       max("CycleTimeSeconds") AS maximum_seconds,
       avg("CycleTimeSeconds") AS average_seconds
FROM production_result_events
WHERE "Disposition" = 'PRODUCTION' AND "ResultAt" >= now() - interval '30 days'
GROUP BY "ProcessType";

SELECT "MachineId", count(*) AS negative_records,
       min("CycleTimeSeconds") AS minimum_seconds,
       max("CycleTimeSeconds") AS maximum_negative_seconds
FROM production_result_events
WHERE "Disposition" = 'PRODUCTION' AND "CycleTimeSeconds" < 0
  AND "ResultAt" >= now() - interval '30 days'
GROUP BY "MachineId" ORDER BY negative_records DESC LIMIT 20;

SELECT 'hourly' AS source, "ProcessType", sum("CycleTimeTotalSeconds") AS total_seconds,
       sum("CycleTimeSamples") AS samples,
       sum("CycleTimeTotalSeconds") / NULLIF(sum("CycleTimeSamples"), 0) AS average_seconds
FROM production_hourly_summaries WHERE "BucketStart" >= now() - interval '30 days'
GROUP BY "ProcessType"
UNION ALL
SELECT 'archived_daily', "ProcessType", sum("CycleTimeTotalSeconds"), sum("CycleTimeSamples"),
       sum("CycleTimeTotalSeconds") / NULLIF(sum("CycleTimeSamples"), 0)
FROM production_daily_summaries WHERE "ProductionDate" >= current_date - 30
GROUP BY "ProcessType";
SELECT "MachineId", "ResultAt", "ReceivedAt", "CycleTimeSeconds", "SourceLogId"
FROM production_result_events
WHERE "Disposition" = 'PRODUCTION'
  AND ("CycleTimeSeconds" < 0 OR "CycleTimeSeconds" > 86400)
  AND "ResultAt" >= now() - interval '30 days'
ORDER BY abs("CycleTimeSeconds") DESC LIMIT 10;
ROLLBACK;
