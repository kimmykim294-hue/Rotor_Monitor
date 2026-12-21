# Rotor Monitor production readiness

## Rollout

1. Preserve the current deployment, PostgreSQL backup, data protection keys and MES receipt directory. Verify restore on an isolated host. Keep the existing absolute MesArchive__TrialReceiptDirectory across releases. If unset, the current default is App_Data/mes-trial-receipts under the published API directory. Do not switch directories while receipts are outstanding.
2. Drain writes and stop old workers before upgrading. Ensure machines buffer and retry during maintenance. Deploy the API and web bundle together after migrating the correct database.
3. Apply EF Core migrations through 20261219182000_QueueOrder with the migration account. 20261219181000_PlanningRecovery adds planning ownership, heartbeat and the active_mes_holds view. QueueOrder uses CREATE INDEX CONCURRENTLY outside a transaction. Use EF database update or a reviewed non-transactional deployment step. Do not wrap concurrent index creation in a transaction or DO block. Check pg_index.indisvalid for ix_mes_delivery_queue_order after any interrupted deployment and resolve an invalid index before retrying. Grant the runtime role SELECT on active_mes_holds if default privileges do not cover new views.
4. Check /health/live and /health/ready separately. Startup returns 503 for ordinary traffic until the initial database check succeeds with no pending migrations. After startup /health/ready continues to check connectivity and migrations. Configure the upstream health probe accordingly.
5. Watch /metrics database.connections.requests and workers, System Jobs, and the age of the oldest eligible delivery. Connection timings include pool wait and physical open. Active counts are EF estimates. Performance__WorkerConnections defaults to at most 16 carved out of the configured connection ceiling. Budget across all replicas and other applications. Both pools need at least two slots. The first active delivery leases one PostgreSQL session for coordination. Concurrent WO keys share that session, preserving exclusion with transaction locks for manual cancellation, recheck and closure. Data connections are returned between EF operations. The five-minute cancellation deadline is cooperative. A slow owner never loses exclusion solely because a timer expired. A terminated owner loses its PostgreSQL session locks. Use session pooling, never a transaction-pooling proxy for these locks.
6. On rollback stop new workers before restoring the preceding application. Preserve evidence and the added schema. Never replay an older database backup against live MES without reconciling post-backup sends.

## Operational behavior

- Planning login requirements and production retention are unchanged. Reclaim interrupted RUNNING slots after ten minutes without renewal. The planning worker checks up to two expired slots per cycle in addition to scheduled slots.
- JobControl__MesReceiptRetentionDays set to 0 enables early cleanup in the hourly maintenance pass. Only SENT deliveries with ACCEPTED evidence, no unresolved attempts, and a ten-minute settling period qualify. Recent, unconfirmed, inaccessible and unmatched files stay on disk. A positive value retains the configured days. Do not manually purge the directory.
- mes-yield-audit checks up to eight recent orders per cycle with a ten-minute grace period and two-hour lookback. It uses the existing MES data session and only reads yield. Inspect DEGRADED results against MES. Aggregated totals cannot prove serial identity. No reconciliation sends are issued.
- The production channel coalesces overflow into a refresh notification. Verify browser reconnection and the global MES bell before rollout.

## Reproducible checks

Run the integration executable with ConnectionStrings__RotorMonitor pointing to an isolated localhost PostgreSQL cluster with database creation rights. Use --check-startup, --check-planning-flags, --check-open-orders, --check-mes-responses, --check-mes-flow and --check-mes-flow --check-resilience separately. --benchmark-daily-overview seeds 450000 events. performance/queue-order-review.sql uses a temporary table and rolls back.

The web tests require node --experimental-vm-modules --test with the performance/*.test.mjs files. Run ESLint on src and a production Vite build.

## Additional regression commands

Use the same isolated integration fixture and append one of the following switches to --check-mes-flow for each run.

- --machine-burst releases 200 simultaneous requests against one WO with 32 admission slots. Each result is replayed with the same event ID. The reported p95 includes queueing and replay.
- --crash-http starts a child sender, waits for its POST to a loopback TCP endpoint and kills that child while the response is pending. The replacement worker must hold the result for verification without another send.
- --check-resilience advances a synthetic clock through two hours of transport failure, validates delayed yield, drains 72 serials, checks the audit and receipt cleanup, then exercises the migration script.
- --route-recovery, --verified-recovery, --discovery-loop, --group-discovery and --no-login exercise individual flow variants.

Run node performance/system-jobs-browser.mjs .tmp/review-web after building the web app to that directory. The test opens six temporary Chrome tabs and supplies fixture data. Append --soak-72h to write one JavaScript heap sample per minute to .tmp/browser-soak-PID.jsonl. A final result record indicates completion. Place an empty file with the same path plus .stop to terminate the run on the next check. This does not monitor backend memory. Keep this build directory unchanged during the run.

## Long-running tests

The --outage-soak-72h integration switch exercises the MES HTTP circuit with an in-memory handler. It simulates two active hours of outage and 70 active hours online. It does not use a database or contact MES. Recovery and sufficient successful samples are required. The browser fixture exercises a static test build in Chrome. Run with --check-resume separately to simulate a sleep gap and socket loss.

Run performance/soak-status.ps1 to inspect the newest logs under .tmp (browser-soak-*.jsonl and mes-soak*/outage-*.jsonl). Cumulative mode skips tick gaps over three seconds and records RESUMED. Browser connection failures restart the test browser up to four consecutive retries. Use CoveredHours and RemainingHours for progress. STALE means no recent samples. Append .stop to a log filename and create that empty marker to stop its process. Sleep is supported while processes survive. Reboot or termination requires a new run. These component checks do not establish uninterrupted uptime or production database performance.

## Isolated results on 19 December 2026

- PostgreSQL 18, 20 million synthetic queue rows including 200000 pending. A backward index-only scan at offset 1000 for ten IDs took 5.027 ms in one sample. This is not API response time.
- The fixture occupied 1002 MB. Cluster WAL advanced 3546 MB during the load and index exercise, including other activity. Autovacuum was enabled. The restored table recorded an automatic vacuum and analyze. Group counts, ID sums and timestamp bounds matched after pg_dump and pg_restore. The reusable fixture is performance/queue-scale-check.ps1.
- The service-level burst check retained 200 events from 200 machine identities on one WO, with 200 duplicate submissions. P95 including admission and replay measured 20.43 s during other disk work, 15.47 s when run separately and 8.35 s after avoiding the redundant planning upsert. These single-run timings do not establish a throughput guarantee.

## Outstanding environment validation

Validate sustained ingestion over HTTP during an outage, memory and WAL under the combined workload, the actual production backup restore procedure and browser behavior with live data. The historical dashboard benchmark exercises the service and cache, not browser rendering or the plant network. Validate retention separately before changing its schedule.
