# Group A production archive

The unit of retention is one work order and process. Active orders have no deadline.
Thailand calendar time determines the two-month compression date and the first anniversary.
Manual closure uses the existing admin workflow. The closure cancels outstanding sends and
does not label them successful. Automatic closure requires MES confirmation. Pending delivery,
locks, unresolved recovery, live production and open issues prevent archival. The existing
30-day cleanup for rejected and late operational events is independent.

## Deployment

1. Finish any daily-only archive already in progress. Pause old retention workers during upgrade.
   Back up PostgreSQL and verify restore in isolation. Preserve existing MES receipt and key storage.
2. Apply migration `20261221090000_ProductionArchive` with the database migration account.
   Give the application role SELECT on `production_daily_fallback` and SELECT and INSERT on
   `production_archive_chunks` if the application does not own those objects.
3. Deploy the matching API and frontend. Drain old replicas before the first archive run.
   Old overview queries would double count retained hourly rows and daily summaries.
4. Confirm an archived WO in WO Yield. Compare machine and part totals, both distributions,
   the operator time, details and a filtered XLSX against the original.
5. Check the retention job log including the Blocked list and compare the queue against the daily intake.
   There is no automatic migration on API startup.

## Operations

The hourly retention pass uses the existing PostgreSQL advisory lock. Archive starts in
the configured plant window [01:00, 05:00). A pass may finish outside the window.
Retention settings include ArchiveEnabled, ArchiveStartHour, ArchiveEndHour,
ArchiveChunkSize (1 through 1000), ArchiveBatchDelayMs, BatchSize and MaxBatchesPerRun.
A budget of 50 successful batches per hour in four hours can clear at most 200 full
1000-row chunks per day. Partly full chunks, small orders and failed checks reduce that number.
Watch the backlog per process. ArchiveEnabled stops new compression and source pruning,
not the independent annual and operational cleanup jobs.

Chunk 0 stores the yield and distribution projections, part counts and machine page directory.
Positive chunk numbers store ordered attempts and their related records. Publication, the
first deletion batch and the work order state change share one transaction. Before publication
a failed attempt rolls back and starts from scratch. After publication the hot cleanup resumes
from archive_next under the same WO lock. Do not edit payloads, cursors or completion flags.
A damaged or missing chunk stops its cleanup. Restore from a verified backup and investigate.
The final process purge waits for the ranking rounds for named operators. A missing or
incomplete month must be investigated before expiry. Never create placeholder rounds.
Legacy daily-only history cannot recover previously deleted details.

The archive stays in PostgreSQL. Reading a page decompresses one machine-relevant chunk in
memory plus the manifest. The existing XLSX writer uses a temporary file deleted on close.
Include database indexes, WAL, free space and backups in capacity planning. No new archive PVC
is required. Downgrade is blocked while archive payloads exist.

## Read-only checks

```sql
SELECT "ProcessType", count(*) AS due
FROM work_order_process_summaries
WHERE ("Status"=2 AND "PurgeAfter"<=now())
   OR ("Status"=3 AND "DetailRetentionCompletedAt" IS NULL)
GROUP BY 1;

SELECT summary_id, count(*) FILTER (WHERE chunk_no>0) AS chunks,
       sum(row_count) AS attempts, sum(raw_size) AS uncompressed_bytes,
       sum(octet_length(payload)) AS compressed_bytes
FROM production_archive_chunks GROUP BY 1;
```

## Verification

Run from tests/Retention.Integration with a localhost integration connection that can create
disposable databases. The load test skips user triggers only while seeding the disposable
bulk fixture. It measures capture and cleanup directly, without worker sleeps or hourly limits.

```powershell
dotnet run -c Release -- --check-retention-isolated --archive-load
dotnet run -c Release -- --check-ranking
```

For a full backup round trip, point PG_BIN to the PostgreSQL client tools if they are
outside PATH. The following check creates a second disposable database, restores the dump
and reads the restored result pages from twelve concurrent contexts.

```powershell
$env:PG_BIN = 'C:/Program Files/PostgreSQL/18/bin'
dotnet run -c Release -- --check-retention-isolated --archive-restore
```

The local load run on 2026-12-21 took 1.1, 5.6 and 37.6 seconds for 1k, 10k and 100k synthetic
rows respectively, including the source cleanup loop. The first transaction of the largest
test took 19.6 seconds and held the WO lock. These figures exclude data preparation, scheduling
and production traffic. Measure again with representative part counts and MES history on staging.
