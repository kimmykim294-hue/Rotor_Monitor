# Rotor Monitor performance checks

For delivery idempotency, transaction retry and concurrent retention/ingestion
regressions, see [IngestionChecks](IngestionChecks/README.md). That suite uses a
separate local PostgreSQL test cluster and never reads the application DB settings.

## Overview push regression checks

From the repository root:

```powershell
node --experimental-vm-modules --test performance/overview-stream.test.mjs
dotnet run --project performance/OverviewStreamChecks/OverviewStreamChecks.csproj -c Release
```

These check the real client hook with mocked clocks/transport and the real server
subscription registry. They are not database, browser or 100-connection load tests.

Before production rollout, use staging with realistic data and 100 authenticated
SignalR clients subscribed with `SubscribeOverview(1)`. Verify:

- Network shows `OverviewSnapshot` / `OverviewChecked` frames, with no repeating
  `/dashboard/overview` fetches while the stream is healthy.
- All clients see new results and heartbeat expiry within one 5-second broadcast
  round plus query/transport time; repeat across the plant midnight boundary.
- 100 clients on the same period produce one shared query computation per round,
  not 100. Repeat with 1/7/30-day subscribers (at most three active periods).
- Closing/hiding every Overview stops its broadcast database work. Opening it again
  restores a current snapshot. Switching periods rapidly never shows the wrong period.
- Block WebSockets, restart API, and restore connectivity: fallback runs no faster
  than once per 30–40 seconds per visible client, then stops after push recovery.
- Acknowledging/resolving production issues updates Overview on the next round.
- Observe PostgreSQL query duration/CPU and ingestion latency concurrently. No load
  capacity guarantee can be inferred from the deterministic regression checks.

The HTTP k6 test below measures REST fallback capacity, not normal push traffic.

Run after loading production-like data (recommended: at least 10 million raw events):

```powershell
k6 run -e BASE_URL=http://localhost:5098 -e DASHBOARD_USERS=100 -e DURATION=5m dashboard-load.js
```

Acceptance targets:

- Overview p95 below 500 ms
- HTTP error rate below 1%
- ingestion remains current while 100 dashboard clients are connected
- PostgreSQL CPU and I/O do not grow with the raw-event row count for Overview requests

For slow queries, enable PostgreSQL `pg_stat_statements` and run `EXPLAIN (ANALYZE, BUFFERS)` on the statements reported with the highest total execution time. Overview and production-output queries should use `production_hourly_summaries` or `production_daily_summaries`, not aggregate `production_result_events`.

To compare stored summaries with source records without changing data:

```powershell
dotnet run --project SummaryAudit/SummaryAudit.csproj -c Release
```

The audit exits with code 1 if any totals differ. It also reports how many retests, duplicate IDs, late results, out-of-order test timestamps, and archived work orders are present in the database. Run it with a production-like copy containing those cases to exercise each path.
