# Machine process switching

Deploy the API and web together. Stop all old API writers before applying
`update-production-20261111.sql`, then start the new API. The script is idempotent
and starts after migration `20261105062005_AddMachineDeviceName`; apply earlier
deployment migrations first. The API's normal startup migration is an alternative
to applying this SQL manually. Back up the database using the normal release procedure.

No production database has been updated as part of this change.

## Contract

- MAC remains the global computer identity; deviceName remains computer metadata.
- Send an explicit `processType` on every heartbeat and result:
  `ACTIVE_BALANCE` or `AUTO_INSERT_MAGNET_RUBBER`.
- Only heartbeat changes an existing computer's current process. First-ever
  production can provision an initial process until a heartbeat is received.
- Each accepted heartbeat uses server ingress time (PostgreSQL microsecond precision).
  Earlier/equal ingress requests that acquire the lock later are ignored.
- Heartbeat changes, job reset, episode counters and switch audit commit atomically.
  Registration and production share the transaction-scoped PostgreSQL machine lock;
  production takes the work-order lock first. This also works across API instances.
- Results retain their own process. Buffered results cannot change current process
  or restore a live job from before the latest switch; each process keeps its own
  production context, WO/operator timeline, production runs and status counters.
- Do not run two independent heartbeat producers for different processes on one MAC.
  New arrivals are interpreted as intentional switches. Distinguishing a delayed
  heartbeat on the network from an intentional switch requires a future client
  session/sequence protocol; server locks cannot infer that intent.
- API hosts need synchronized clocks for server-ingress ordering across instances.

## UI / history

The MC detail retains existing layout and Today / Last 7 days / Last 30 days.
Balance / Insert selects the data view, not the computer's assignment. The selected
period is retained across switches; process views remount to discard old requests.
Current process is separately identified. Historical jobs are labelled Latest Production.
The directory retains historical process membership with a Moved filter and current
process label; moved machines do not inflate online/offline counts in the former process.
Overview remains current-assignment based. Existing raw-data retention policies remain.

The process-history panel shows recorded heartbeat transitions, with pagination.
The migration preserves known legacy assignment, current WO and lifetime counters;
it does not invent dates or counts of switches before tracking began. Membership
is retained separately even if raw results are archived.

## Verification

`performance/ProcessSwitchChecks` creates new databases only on a separate localhost
PostgreSQL cluster at port 16459, user rotor_test. It never loads app credentials.
Run `dotnet run --project performance/ProcessSwitchChecks -c Release`.
Checks cover migration/backfill/idempotence, round trips, stale heartbeat, buffered
results, competing heartbeats, concurrent ingestion, rollback, per-process query
and status statistics, and mixed heartbeat/ingestion workload.

Run `node performance/process-switch-ui-checks.mjs` for rendered page/request checks,
and `npm run build` / `npm run lint` in Rotor_Monitor_Web.
