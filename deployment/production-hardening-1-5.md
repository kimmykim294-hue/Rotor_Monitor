# Production hardening: audit findings 1–5

This change covers overview snapshot consistency, per-machine batch ordering,
late production-history events, process-aware status durations, and fresh-event
selection on the overview. Audit findings 6–10 remain separate work.

## Behavior

- Overview computes all fields in one PostgreSQL RepeatableRead transaction.
  The cache is populated only after successful commit.
- Batch ingestion groups by normalized MAC, accepts each machine's events in
  input order and parallelizes independent machines within BatchParallelism.
  ReceivedAt uses server time at each acceptance and PostgreSQL microsecond
  precision, rather than synthetic 100ns offsets. Retry partial batches with
  the original event IDs, as before.
- Late results are attached to a matching historical run when possible.
  If no historical interval matches, a closed point record preserves the
  result count without inventing a running interval or closing the live run.
  Operator first/last timestamps cannot move in the wrong direction.
- Duration accounting subtracts other-process assignment intervals obtained
  from machine_process_changes. They appear as Other process, do not count
  as Offline, and are excluded from the Online-percentage denominator.
  Time before tracking began remains No data.
- An event overrides an Overview machine snapshot only if its heartbeat
  timestamp is valid and at least as recent as the snapshot timestamp.

## Deployment and checks

Deploy backend and frontend together. These five fixes add no migration;
the earlier status-duration migration and process-switching tables must
already exist. No repair or rewrite of existing production-history records
is performed. Previously invalid run intervals need a separate audited repair.

After restart, verify:

1. Overview totals agree with production summaries during the archive window.
2. A queued batch for one machine ends with its final input item's current WO;
   independent machines still process concurrently.
3. A buffered result for an old WO does not close the current production run.
4. A machine switched away and back shows Other process time rather than
   extra Offline time; all duration segments still sum to the selected period.
5. Reconnecting SignalR does not restore an older machine status.

## Automated verification

From repository root:

```powershell
node --experimental-vm-modules --test performance/overview-stream.test.mjs performance/duration-refresh.test.mjs performance/latest-machine-state.test.mjs
node performance/average-rpm-render-checks.mjs
dotnet run --project performance/DurationChecks/DurationChecks.csproj -c Release -p:UseAppHost=false
```

DurationChecks reads application configuration to connect, then writes only
session-local TEMP tables copied from the existing schema. It checks SQL duration
accounting, process switches, late results, batch scheduling/cancellation and
the isolation level of every actual Overview reader. Additional checks for
findings 6–10 are documented in production-hardening-6-10.md. Its tables disappear on
disconnect. No migrations or production-data writes are made by this test.

The checks do not simulate every archive/ingestion interleaving or production
traffic volume. Representative staging load and post-deployment observation
are still needed; passing these checks is not a capacity guarantee.
