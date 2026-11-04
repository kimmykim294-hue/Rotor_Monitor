# Machine status statistics

## Shared contract

Authenticated read: `GET /machines/{machineId}/status-statistics?status=ALARM&days=7`.
Supported statuses: CALCULATE (legacy CALCULAT), ALARM (ERROR), MAINTENANCE.
Days: 1, 7, 30; default 1. Invalid status/range returns 400, unknown machine 404.
Response: machine identity, normalized status, lifetimeCount, latestAt, from, to,
bucket, timeZone, total, items[{bucketStart,count}]. Counts are status episodes,
not repair completions or downtime durations. The old calibration-statistics
endpoint remains a compatibility adapter to the same query implementation.

## Persistence and counting

`machine_status_events` stores machine ID, normalized status, server-assigned
occurredAt/receivedAt,
and the first message of each episode. `(MachineId, Status, OccurredAt)` has a unique
index used by the time-range query. Machines hold independent lifetime counters and
latest occurrence timestamps, so lifetime summaries do not scan the entire history.

An accepted newer heartbeat entering a tracked status starts an episode. Repeated
heartbeats, alias changes (ALARM to ERROR), or message changes within that status
do not start another episode. Leaving and re-entering does. A display-only offline
timeout does not end the persisted episode. Existing active statuses at deployment
are not retroactively counted. Events, counters and heartbeat state commit together
under the existing machine advisory lock. A failed write rolls back all three.
Alarm work-order completion behavior remains unchanged and runs after that commit.

The query aggregates in PostgreSQL, uses Bangkok hour/day boundaries and a half-open
`[from,to)` window, and fills missing buckets with zero. A repeatable-read transaction
keeps counters and event aggregation consistent during concurrent ingestion.
History and lifetime counters are independent of work-order retention. No automatic
history purge has been introduced; a retention policy requires a separate decision.

## UI and lifecycle

One StatusStatistics component and useStatusStatistics hook serve all three tabs.
The selected tab mounts on demand. Only opening it, changing its own period, or
Refresh/Retry triggers an API call. No heartbeat/production-event polling.
The request key contains machine, status and period. Switching or closing cancels
the previous request; stale responses are ignored. Requests time out in 15 seconds.
Manual refresh retains the graph with a loading indicator; failure preserves old
data with an error. New status/period selections never show the old data as new.

## Deployment

Back up the database and stop old API instances before applying
`20261029061837_UnifyMachineStatusStatistics` (normal startup applies migrations).
It renames the existing calibration table in place, labels those rows CALCULATE,
preserves IDs, messages, timestamps and calibration lifetime counts, then adds
Alarm/Maintenance counters initialized to zero. No fabricated historical data.
Deploy the new API and frontend together: do not run an old API against the renamed
table. Automatic downgrade is intentionally blocked to avoid losing new history;
use a reviewed forward fix or restore a pre-upgrade backup during maintenance.

## Checks

- `dotnet run --project performance/CalibrationChecks -c Release`: uses temporary
  session tables only; episode counting, rollback/retry, status isolation, aliases,
  timezone boundaries, zero buckets, and actual migration SQL with legacy data.
- `node performance/calibration-ui-checks.mjs`: deterministic hook harness for
  no heartbeat refetch, status/period isolation, abort, errors, timeout and cleanup.
- Frontend build and ESLint. These checks are not a live-browser or load test.
