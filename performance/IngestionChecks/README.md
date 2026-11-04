# Ingestion / retention concurrency checks

This console suite uses actual services and PostgreSQL transactions. It never reads
application connection strings. It creates a unique `rotor_checks_*` database on a
**separate localhost test cluster**, port 55439, user `rotor_test`. Do not assign this
port/user to a production cluster. The suite intentionally retains its test DB.

Start an isolated PostgreSQL cluster with those settings, then from the repo root:

```powershell
dotnet run --project performance/IngestionChecks/IngestionChecks.csproj -c Release
```

Checks include repeated EventId, reused sourceLogId with a new EventId, parallel
duplicate submissions, rollback/retry after raw insert, retry exhaustion, and a
deterministically paused archive concurrent with ingestion in both commit orders. Query interception
injects serialization failures and pauses retention only in this test program.
No interceptor is registered in the application.

## Production contract

- Retry a delivery with the **same EventId and sourceLogId**. Existing EventId returns
  `accepted: true, duplicate: true`, without production/incident counter changes.
- An existing `(machineId, sourceLogId)` attached to a different EventId returns
  **409**, `SOURCE_LOG_CONFLICT` in the problem title. Do not blindly regenerate
  identifiers to work around this conflict. A genuinely new test needs a new log ID.
- Serialization failures (40001) and deadlocks (40P01) retry the complete transaction
  up to four attempts with backoff/jitter and cleared EF tracking. Exhaustion returns
  **503** with `Retry-After: 1`; the sender must persist and retry the original event.
  Network/ambiguous commit errors are not blindly retried by this wrapper.
- Ingestion and retention take the same transaction-scoped WO advisory lock, then
  ingestion takes its machine lock. Retention rechecks eligibility after acquiring
  the lock. Ingestion committed first is included in archived summaries. If archive
  committed first, subsequent results remain operational evidence, not production.
- Deduplication here relies on retained raw records. Once retention deletes a record,
  its identifiers no longer prove a prior delivery. This change does not introduce
  an indefinite idempotency ledger or restore evidence previously purged.
- A batch is still processed item by item, not atomically as a whole. If an item
  fails, preceding accepted items stay committed; replay with their original IDs.

No schema migration is required for this concurrency change. Existing archived
totals are not automatically recalculated or repaired.
