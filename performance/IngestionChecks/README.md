# Ingestion / retention concurrency checks

This console suite uses actual services and PostgreSQL transactions. It never reads
application connection strings. It creates a unique `rotor_checks_*` database on a
**separate localhost test cluster**, port 55439, user `rotor_test`. Do not assign this
port/user to a production cluster. The suite intentionally retains its test DB.

Start an isolated PostgreSQL cluster with those settings, then from the repo root:

```powershell
dotnet run --project performance/IngestionChecks/IngestionChecks.csproj -c Release
```

Checks include repeated EventId, parallel duplicate submissions, rollback/retry
after raw insert, retry exhaustion, and a
five-machine parallel workload on one WO/process with per-machine ordering, plus a
deterministically paused archive concurrent with ingestion in both commit orders. Query interception
injects serialization failures and pauses retention only in this test program.
No interceptor is registered in the application.

## Production contract

- Retry a delivery with the **same EventId**. Existing EventId returns
  `accepted: true, duplicate: true`, without production/incident counter changes.
- Serialization failures (40001) and deadlocks (40P01) retry the complete transaction
  up to four attempts with backoff/jitter and cleared EF tracking. Exhaustion returns
  **503** with `Retry-After: 1`; the sender must persist and retry the original event.
  Network/ambiguous commit errors are not blindly retried by this wrapper.
- Ingestion takes a shared transaction-scoped WO advisory lock while retention takes
  the matching exclusive lock. Results from several machines can run concurrently,
  while retention waits for all in-flight ingestion to finish. Ingestion then takes
  serial and machine locks in a fixed order. Retention rechecks eligibility after acquiring
  the lock. Ingestion committed first is included in archived summaries. If archive
  committed first, subsequent results remain operational evidence, not production.
- Deduplication here relies on retained raw records. Once retention deletes a record,
  its identifiers no longer prove a prior delivery. This change does not introduce
  an indefinite idempotency ledger or restore evidence previously purged.
- A batch is still processed item by item, not atomically as a whole. If an item
  fails, preceding accepted items stay committed; replay with their original IDs.

The part-progress projection migration backfills current PASS quantities from
`serial_latest_results`; existing archived totals are not recalculated or repaired.
