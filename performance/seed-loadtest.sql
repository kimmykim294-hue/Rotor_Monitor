\set ON_ERROR_STOP on
\timing on

BEGIN;

INSERT INTO machines
    ("MachineId", "MachineName", "GroupName", "LineName", "StationName", "IsActive",
     "RegistrationSource", "FirstSeenAt", "LastSeenAt", "CreatedAt", "UpdatedAt")
SELECT 'LOAD-M' || lpad(g::text, 3, '0'), 'Load machine ' || g, 'LOAD',
       'LINE-' || ((g - 1) % 10 + 1), 'STATION-' || g, true, 'LOAD_TEST',
       now() - interval '365 days', now(), now() - interval '365 days', now()
FROM generate_series(1, 100) g;

INSERT INTO work_orders
    ("WorkOrderNumber", "Model", "TargetQty", "ActualQty", "CurrentPassQty", "CurrentFailQty",
     "PassAttemptQty", "FailAttemptQty", "Status", "FirstResultAt", "LastResultAt", "CreatedAt", "UpdatedAt")
SELECT 'LOAD-WO-' || lpad(g::text, 3, '0'), 'LOAD-MODEL-' || ((g - 1) % 10 + 1),
       100000, 9000, 9000, 1000, 9000, 1000, 'ACTIVE',
       now() - interval '30 days', now(), now() - interval '30 days', now()
FROM generate_series(1, 100) g;

INSERT INTO machine_states
    ("MachineId", "Status", "CurrentWorkOrder", "ProgramVersion", "LastHeartbeatAt", "UpdatedAt")
SELECT 'LOAD-M' || lpad(g::text, 3, '0'),
       CASE WHEN g % 20 = 0 THEN 'ERROR' WHEN g % 4 = 0 THEN 'STANDBY' ELSE 'RUN' END,
       'LOAD-WO-' || lpad(g::text, 3, '0'), 'load-1.0', now(), now()
FROM generate_series(1, 100) g;

INSERT INTO production_hourly_summaries
    ("BucketStart", "MachineId", "WorkOrder", "PassAttempts", "FailAttempts", "Output",
     "CycleTimeTotalSeconds", "CycleTimeSamples", "RpmTotal", "RpmSamples", "UpdatedAt")
SELECT date_trunc('hour', now()) - (h || ' hours')::interval,
       'LOAD-M' || lpad(m::text, 3, '0'), 'LOAD-WO-' || lpad(m::text, 3, '0'),
       45, 5, 45, 600, 50, 75000, 50, now()
FROM generate_series(0, 719) h
CROSS JOIN generate_series(1, 100) m;

INSERT INTO production_daily_summaries
    ("ProductionDate", "MachineId", "WorkOrder", "PassAttempts", "FailAttempts", "Output",
     "CycleTimeTotalSeconds", "CycleTimeSamples", "RpmTotal", "RpmSamples", "UpdatedAt")
SELECT current_date - d,
       'LOAD-M' || lpad(m::text, 3, '0'), 'LOAD-WO-' || lpad(m::text, 3, '0'),
       900, 100, 900, 12000, 1000, 1500000, 1000, now()
FROM generate_series(31, 365) d
CROSS JOIN generate_series(1, 100) m;

INSERT INTO production_result_events
    ("EventId", "ResultAt", "SentAt", "ReceivedAt", "MachineId", "MachineName", "GroupName",
     "LineName", "StationName", "WorkOrder", "SerialNumber", "AttemptNo", "Result", "Disposition",
     "CycleTimeSeconds", "JigIdsJson", "Shift", "RPM_Ref")
SELECT md5(g::text)::uuid,
       now() - ((g % 2592000) || ' seconds')::interval,
       now() - ((g % 2592000) || ' seconds')::interval,
       now() - ((g % 2592000) || ' seconds')::interval + interval '1 second',
       'LOAD-M' || lpad(((g - 1) % 100 + 1)::text, 3, '0'),
       'Load machine ' || ((g - 1) % 100 + 1), 'LOAD',
       'LINE-' || ((g - 1) % 10 + 1), 'STATION-' || ((g - 1) % 100 + 1),
       'LOAD-WO-' || lpad(((g - 1) % 100 + 1)::text, 3, '0'),
       'LOAD-SERIAL-' || g, 1,
       CASE WHEN g % 10 = 0 THEN 'FAIL' ELSE 'PASS' END, 'PRODUCTION',
       12.0, '[]'::jsonb, CASE WHEN g % 2 = 0 THEN 'DAY' ELSE 'NIGHT' END, 1500
FROM generate_series(1, 1000000) g;

INSERT INTO production_issues
    ("MachineId", "WorkOrder", "Category", "Status", "ActiveKey", "FirstSeenAt", "LastSeenAt",
     "LastResultAt", "OccurrenceCount", "LastEventId", "LastSerialNumber", "LastFailureCode",
     "LastFailureMessage", "ReopenedCount")
SELECT 'LOAD-M' || lpad(g::text, 3, '0'), 'LOAD-WO-' || lpad(g::text, 3, '0'),
       'BALANCE_FAIL', 'OPEN', 'LOAD-ISSUE-' || g, now() - interval '1 day', now(), now(),
       10, md5(('issue-' || g)::text)::uuid, 'LOAD-FAIL-' || g, 'LOAD_FAIL', 'Load-test issue', 0
FROM generate_series(1, 100) g;

COMMIT;
ANALYZE;
