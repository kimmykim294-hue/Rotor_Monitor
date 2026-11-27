# Rotor Monitor database normalization audit

This audit covers every table mapped by `RotorMonitorDbContext`. The target follows the
Camera Gateway approach: compact fixed-value storage, explicit foreign keys, one source
of truth for mutable facts, immutable references for history, and deliberate summaries
for read performance.

## Rules

- Public API values remain stable (`PASS`, `FAIL`, `NG`, process names, and statuses).
- Fixed value strings are stored as `smallint` through strict EF value converters.
- Unknown values make the migration fail before any type is changed.
- High-volume facts use numeric foreign keys rather than repeated business-key strings.
- Historical context never joins to a mutable current-state row. It references an
  immutable production run/assignment snapshot.
- Summary tables remain intentionally denormalized when they avoid scanning raw events.
- One-to-one detail tables use their parent's foreign key as their primary key.
- Schema changes follow expand, backfill, verify, switch, and contract phases.

## Compact value contracts

| Contract | Stored values |
| --- | --- |
| Production result | 1 PASS, 2 FAIL, 3 NG |
| Process | 1 ACTIVE_BALANCE, 2 AUTO_INSERT_MAGNET_RUBBER |
| Machine status | 1 RUN, 2 OFFLINE, 3 STANDBY, 4 MAINTENANCE, 5 CALCULATE, 6 ERROR |
| Work-order status | 1 ACTIVE, 2 COMPLETED, 3 ARCHIVED |
| Result disposition | 1 PRODUCTION, 2 WO_OR_LINE_REJECTED, 3 ARCHIVED_LATE |
| Shift | 0 UNASSIGNED, 1 DAY, 2 NIGHT |

Issue category/action and registration/completion sources will be converted only after a
database preflight enumerates their current values. They are not silently mapped.

## Table-by-table decision

| Table | Decision | Target change |
| --- | --- | --- |
| `machines` | Normalize master | Keep numeric PK; all dependent tables reference it. Store process as smallint. Keep name, device name, MAC, and location here. Registration source becomes compact only after preflight. |
| `machine_states` | Current state | Use `machine_id bigint` as PK/FK and remove the extra surrogate Id. Store status as smallint. Current WO references `work_orders.id`. |
| `machine_process_states` | Current state per process | Use `(machine_id, process)` key. Remove machine business-key text. Current WO uses FK. Keep group/line/station because this is current process membership. |
| `machine_process_changes` | Immutable audit | Use machine FK and smallint previous/current process. Keep timestamps. |
| `machine_status_events` | Immutable event | Use machine FK and compact process/status. Message remains an event snapshot. |
| `machine_production_runs` | Immutable production context | Use machine and WO FKs. This becomes the historical assignment reference for production events. Keep process, start/end, counters and latest operator. |
| `machine_production_run_operators` | Run child | Already correctly normalized. Keep parent FK and unique `(run, operator)`. |
| `machine_activity_events` | Immutable event | Use machine/WO/source-event FKs. Store process and event type compactly after preflight. Previous WO uses nullable FK. |
| `work_orders` | WO master only | Keep WO number, model, target and lifecycle dates/status. Remove actual/current/attempt counters after consumers use process summaries. |
| `work_order_process_summaries` | Canonical process aggregate | Use WO FK and compact process/status. Keep production counters and retention audit. Remove MES columns because group rows are canonical. |
| `work_order_groups` | Canonical MES group aggregate | Use WO FK and compact process. Retain MES quantity, timestamps and error per group. |
| `work_order_group_machines` | Intentional retained summary | Use WO, machine and group FKs. Remove duplicated machine name. Keep PASS count and last source event reference. |
| `work_order_shift_summaries` | Remove | No current API/UI consumer remains after Query WO removal. Stop maintaining it during ingestion and drop the table. Shift remains available on raw events and hourly/daily summaries cover dashboard trends. |
| `work_order_production_scopes` | Retention context | Replace duplicated group/line/station/machine text with production-run or immutable assignment FK. Keep first/last/result count. |
| `production_result_events` | High-volume fact | Use machine, WO and production-run FKs. Store result/process/disposition/shift as smallint. Remove current-master duplicates (machine name and MAC). Move group/line/station history behind the immutable run. Remove `SentAt` after proving it equals `ReceivedAt`. Keep event-specific operator, serial, failure, program, part and source traceability. |
| `balance_result_details` | Optional one-to-one detail | Already follows Camera Gateway pattern. Keep event FK as PK and cascade delete. Apply explicit decimal precision. |
| `serial_latest_results` | Materialized pointer | Keep natural serial/process/operation lookup key plus event FK. Remove copied attempt/result/machine/time after queries join the referenced event. |
| `production_hourly_summaries` | Intentional summary | Keep. Use machine/WO FKs and compact process. Operation stays a constrained code/reference. Add count constraints and explicit numeric precision. |
| `production_daily_summaries` | Intentional summary | Keep with the same normalized dimensions as hourly summary. |
| `production_issues` | Issue aggregate | Currently not used by the UI but retained until separately retired. Use machine/WO/last-event/correction-event FKs. Compact process/status/category after preflight. Remove copied last serial/failure values only if record retention guarantees referenced events remain available; otherwise they are valid snapshots. |
| `production_issue_actions` | Issue audit child | Keep issue FK. Replace event and WO text with nullable FKs. Compact action after preflight. Actor and note remain snapshots. |
| `mes_session_leases` | Security/session state | Already independent and appropriately normalized. Keep hash, protected payload and lease metadata. Add explicit protected payload type/limits based on encryption envelope size. |

## Redundant-field resolution

1. Global result counters were removed from `work_orders`; the compatibility response now
   aggregates canonical process summaries.
2. MES fields remain as an intentional process-level read model used by overview cards and
   completion decisions. `work_order_groups` remains the authoritative per-group source.
3. `MachineName` was removed from `work_order_group_machines`; display names join the machine master.
4. Result, attempt, machine and result-time copies were removed from `serial_latest_results`;
   it is now a compact pointer to the authoritative production event.
5. Machine name/MAC on production events remain intentional reported-at-test snapshots for
   traceability; they are not treated as the current machine-master value.
6. `SentAt` was removed; ingress ordering and the compatibility API field use `ReceivedAt`.
7. The surrogate Id was removed from `machine_states`; `MachineRefId` is its PK/FK.
8. Production scopes retain group/line/station text intentionally because MES Archive must
   remain searchable after raw production-result retention removes the source events/runs.

## Fields intentionally retained as snapshots

- Failure code/message/step on a production event.
- Operator and program version reported for an event/run.
- Production issue last-result context when raw event retention can delete its source.
- Completion actor, source and note.
- MES synchronization error and timestamps per WO group.

## Delivery order

1. Add strict converters, constants and database check constraints.
2. Add numeric FK columns without removing business-key columns.
3. Backfill and validate every FK, including orphan reports.
4. Switch ingestion and queries to numeric references.
5. Introduce immutable run/assignment references for historical context.
6. Remove duplicate aggregate and MES fields.
7. Compact serial-latest rows and event dimensions.
8. Rebuild indexes with numeric dimensions and validate query plans.
9. Drop legacy business-key columns only after dual-read equality checks pass.

No production database migration should be applied without a backup and the generated
preflight report showing zero unknown status values, zero orphan references, and zero
old/new aggregate mismatches.

## Implementation progress

- `work_order_shift_summaries`: application writes removed; reversible drop migration created.
- `production_result_events`: nullable numeric Machine and Work Order FK columns added in
  the expand model; ingestion dual-writes both references; migration validates existing
  business keys, backfills numeric references, and creates FK indexes/constraints.
- The FK columns intentionally remain nullable during rolling deployment. A later contract
  migration will reject remaining nulls and set `NOT NULL` after all API instances dual-write.
- `serial_latest_results` and `work_order_process_summaries`: nullable Machine/WO/Event
  relationships added, existing rows validated/backfilled, and ingestion dual-writes them.
- `machine_production_runs`, `production_hourly_summaries`, and
  `production_daily_summaries`: nullable Machine/WO relationships added with preflight,
  backfill, indexes, and dual-write paths for live ingestion and retention aggregation.
- Machine lifecycle expand phase completed for `machine_states`, `machine_process_states`,
  `machine_process_changes`, `machine_status_events`, and `machine_activity_events`.
  Current WO and activity WO/event pointers are backfilled and dual-written. Activity-to-result
  uses `ON DELETE SET NULL` so raw-result retention cannot delete or block the durable timeline.
- Work-order projection expand phase completed for `work_order_groups`,
  `work_order_group_machines`, `work_order_group_serials`, and
  `work_order_production_scopes`. Existing rows are preflighted/backfilled and a dedicated
  post-projection trigger dual-writes numeric references without changing the established
  latest-serial/PASS-count trigger. Helper event references cascade with raw-event retention;
  retained machine summaries keep their event pointer nullable.
- Production issue expand phase completed for `production_issues` and
  `production_issue_actions`. Machine/WO references are validated and dual-written;
  raw-event references are optional and use `ON DELETE SET NULL`, preserving issue/audit
  history when result retention removes the source event.
- Compact value phase started: production Result is stored as `smallint` across raw events,
  latest-serial rows, and the trigger helper table, while domain/API values remain
  `PASS`/`FAIL`/`NG`. The projection trigger is rebuilt transactionally for numeric codes.
- Work-order lifecycle Status is stored as `smallint` in both work-order master and process
  summary, while domain/API values remain `ACTIVE`/`COMPLETED`/`ARCHIVED`.
- Production-result Disposition and Shift are stored as constrained `smallint` values while
  the domain/API contract remains `PRODUCTION`/`WO_OR_LINE_REJECTED`/`ARCHIVED_LATE` and
  `UNASSIGNED`/`DAY`/`NIGHT`. Raw SQL consumers and the projection trigger use numeric codes.
- Machine Status is stored as a constrained `smallint` in `machine_states`,
  `machine_status_events`, and `machine_status_spans`, while service/API values remain the
  canonical status names. The migration preflight also recognizes the historical aliases
  `RUNNING`, `ONLINE`, `IDLE`, `IDEL`, `CALCULAT`, and `ALARM` and normalizes them safely.
- Production Process is stored consistently as `smallint` (`1 = ACTIVE_BALANCE`,
  `2 = AUTO_INSERT_MAGNET_RUBBER`) across all 14 EF-backed process columns plus the raw
  `work_order_group_serials` and `machine_status_spans` tables. The migration validates every
  source table first, suspends both projection triggers, converts keys/index dimensions, and
  restores the exact current trigger definitions in the same transaction. Raw SQL call sites
  explicitly bind numeric codes; domain and API values remain unchanged.
- Operational fixed values are compact and constrained: issue category/status/action,
  machine activity event type, machine registration source, and WO completion source all use
  strict `smallint` converters with migration preflight checks while APIs retain string names.
- Contract phase completed for required Machine/WO references across facts, projections,
  aggregates, lifecycle state and issues. The projection function writes numeric references
  in its initial insert so `NOT NULL` enforcement is safe; helper-table references are required.
- Proven duplicate columns were removed: seven WO counters, event `SentAt`, and retained-group
  machine name. `machine_states` now uses its Machine FK as the primary key.
- `serial_latest_results` is a pointer projection; result details are joined from its required
  source event instead of copied into five additional columns.
- Decimal storage now has explicit `numeric(18,6)` precision. Targets and aggregate/projection
  counts have database check constraints. Raw negative cycle-time values remain permitted as
  diagnostic source data and are excluded from operational aggregates by application logic.
- EF reports no pending model changes. The complete migration chain was applied successfully
  on 26 Nov 2026. Deployment-time recovery created one missing machine master from its latest
  production snapshot, preserved 21 activity rows whose source events had expired by retention,
  and normalized legacy blank process values from their event/machine context.
