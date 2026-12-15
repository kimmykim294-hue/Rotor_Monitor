# WO → Group → Machine

The Machines / Work Orders tab uses only groups found in accepted production
results for that WO and the selected process (Balance or Insert). Group names are
trimmed and uppercased. MES-only groups are excluded. Each group shows the sum
of its machines' Local PASS quantities. The WO header sums the groups for the
selected process and displays the result alongside the WO target.

Machine quantities count each serial once per WO/process/group using its latest
accepted event (server ingestion order). Retesting moves the contribution to the
latest machine; PASS → FAIL removes it. The same serial can contribute to each
different group. These are local quantities, not allocations of the MES total.
Machines that previously worked on a WO remain under their historical groups.
The header's status counts refer to currently assigned machines.

Group headings show distinct MES destinations with SENT status for the same WO,
process and local group. Multiple destinations share one local total. Without a
confirmed destination the heading uses the local group or "No confirmed MES group". The dashboard keeps showing
local counts while MES delivery is pending or unavailable. During the initial
history backfill, the dashboard warns that quantities may be incomplete.

## Deployment

Back up the destination database before deploying. The API applies the additive
`AddWorkOrderGroupSummaries` migration on startup. It adds group/machine summary
tables, latest-serial projection state, a backfill checkpoint and an INSERT
trigger on `production_result_events`. This changes the database schema; it is not
just a frontend update. The migration briefly locks inserts while installing the
trigger and checkpoint: deploy during the normal API stop/update/start window.
The migration does not rebuild the full history while holding that lock.

New events update summaries in the same transaction as ingestion, under the
existing WO advisory lock. A failed transaction rolls back both event and totals.
Raw production events are treated as immutable. Do not directly edit historical
events to correct these totals; such edits require an explicit rebuild strategy.

Historical data is backfilled in batches of 100 events with a one-second pause.
The checkpoint survives restarts. Lock timeout is 500 ms and statement timeout
is 5 seconds per batch; failed batches retry without advancing their checkpoint.
Multiple backfill workers coordinate through a locked checkpoint row. New events
win over older backfill events. Retention pauses until backfill completes so it
cannot remove source history prematurely. Existing raw history already purged
before this release cannot be reconstructed by this feature. The UI shows a
preparing-history message while backfill is incomplete.

Group/machine summaries remain after archival for historical membership; serial
projection state is removed when every operation in the process is archived.
Check logs for `WO group history backfill is complete` after rollout. Completion
requests a MES sync; active MES/bearer credentials are still required.

## Load controls and verification

- The directory reads only summaries for the current page. Group details use
  three batched queries regardless of the number of machines; raw result history
  is not read by this page. Existing overview/detail latest-group snapshots keep
  their previous contract and are refreshed by the worker.
- MES sync has a PostgreSQL session advisory lock per database. Each request
  batches at most 100 WOs, with at most 10 batches per worker cycle and a one-second
  gap. Eligibility uses the configured interval, normally 10 minutes. Failures
  stop the cycle; attempted timestamps avoid immediate repeated requests. No
  request is made when merely expanding a group.
- One directory request runs at a time. Polling waits 30 seconds after completion,
  pauses in hidden tabs and aborts obsolete requests on navigation. Group panels
  use native details/summary and do not fetch when expanded.
- The summary projection adds database work per accepted event. This is not a
  zero-cost change. Validate representative machine traffic before broad rollout.

Tests: `performance/GroupChecks`, `performance/IngestionChecks`, and
`node performance/group-ui-checks.mjs` and `node performance/group-render-checks.mjs`.
Database checks deliberately use a separate
PostgreSQL cluster on `127.0.0.1:55439`, never the application's configured DB.
GroupChecks uses role `group_test`; IngestionChecks uses `rotor_test`. Both create
a fresh test database. Do not run these against a production cluster.

The checks cover historical backfill, replay idempotency, machine transfers,
PASS/FAIL transitions, transaction rollback, MES-only/missing/conflicting groups,
timeout/401/503, concurrent sync exclusion and bounded query counts. The ingestion
checks exercise the actual acceptance service under duplicate requests, injected
serialization errors and retention contention, plus a local before/after timing.
Synthetic measurements are test evidence, not a production capacity guarantee.

### Local verification, 2026-11-05

- Backend build, frontend build, targeted ESLint, component server rendering and
  polling lifecycle checks passed.
- Disposable PostgreSQL 18 cluster: migration/backfill, grouping, retry/rollback,
  retention and concurrent sync scenarios passed.
- With 10,000 raw events, the group-summary reader took median 1.6 ms / p95 2.5 ms
  in one run. Its three queries did not read `production_result_events`; the count
  stayed the same for one and ten requested WOs.
- Raw bulk insert of 10,000 rows cost 5,338 ms with projection versus 1,273 ms
  without projection in that test. The projection does add write work.
- Actual `AcceptAsync` path, 50 sequential events after ten warm-up events:
  baseline median 13.4 ms / p95 24.4 ms; with projection median 12.3 ms / p95
  16.3 ms. This small, sequential test is sensitive to caching and scheduling;
  the lower measured value is not evidence that projection speeds up ingestion.
  It does not substitute for representative concurrent plant load testing.

No production database was migrated or copied during these checks, and no real
MES call was required: error/success responses were supplied by a test handler.
