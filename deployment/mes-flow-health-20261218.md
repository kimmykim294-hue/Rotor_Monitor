# MES delivery health and recovery

## Deploy

The API does not apply migrations on startup. The supplied SQL starts at
`20261218090000_PlanningScheduleFlag` and targets `20261218160000_MesFlowHealth`.
Confirm the source migration, back up PostgreSQL and arrange a maintenance
window. Pause producers and stop API instances after in-flight requests finish.
The initial snapshot blocks writes to mes_delivery and mes_wo_attempt. Allow
space and time for the usage entries and indexes. Apply
[the transactional script](mes-flow-health-20261218.sql) once with errors
configured to stop execution, or target the same version with EF Core.
Start the updated API and web builds together. Check System Jobs for a current
worker heartbeat and recent delivery counts. A database rollback requires
stopping the updated API and reverting to the matching application version.
A schema rollback cannot restore already expired receipt files.

## Operating defaults

All values are in JobControl. Keep the existing hourly send boundary.
The 15 second verification interval is a minimum between eligible checks in the
preparation loop. A busy worker may take longer. A locked order can only resume
confirmation for its existing probe. An unresolved write must be reconciled
before any resend.

| Setting | Default | Effect |
| --- | ---: | --- |
| MesDeliveryParallelism | 4 | Independent lanes, serialized by WO and process |
| MesDeliveryBatchSize | 32 | Work budget per pass |
| MesVerificationSeconds | 15 | Delay before polling pending yield again |
| MesFailureThreshold | 3 | Consecutive connection failures, timeouts, HTTP 408, 429 or 5xx |
| MesPauseSeconds | 30 | Cooldown before a single request tests recovery |
| MesReceiptRetentionDays | 60 | Minimum age for confirmed files |
| MesReceiptBatchSize | 5000 | Maximum records checked per hourly retention run |

Network health and the catalog cache are local to each API process. Catalog
edits through this API invalidate its cache immediately. Other instances refresh
within 30 seconds. Rate and queue metrics come from PostgreSQL. The last MES
sample covers time to response headers and does not guarantee a piece was counted.
Use a shared durable receipt directory when multiple instances serve the same
database. Keep the same MesArchive trial receipt directory during upgrades.
Only settled SENT records with ACCEPTED attempts are cleaned up. Older files
whose source event identity is no longer available stay untouched.

## First-piece discovery and recorded serials

The sender reads /mes/get-mo-pass-yield for the WO. An exact profile hit can
skip Line Info. Other routes come from active catalog entries on the line.
Twin parts use shared groups and the split group for their side. Numbered
ROTOR and ROTOR_BALANCE stages are sequential for single parts. Multiple
destinations use separate receipts and one persisted attempt with each
reply and baseline. The same winner must be seen twice for a multi-group
trial. A conflicting result or interrupted send stays on hold.

At startup and on the 30-second review loop, the API claims one due visible
UNVERIFIED result for a history check with a five-minute cooldown. Recheck
This Serial and Recheck All only reconcile evidence. Try Selected Group can
test an untried eligible destination after the server revalidates the
selection and verifies that the barcode is absent.

For an older acknowledged PASS with three missing yield checks, one matching
barcode in MES, no relevant yield and one eligible alternative, the worker
holds the original and tries one untouched PASS from the same WO, process,
line and part. It stores ReviewProbeId on the original destination before
sending. The original keeps its reservation. After the [route recovery migration](mes-recovered-20261219.sql) the original changes from UNVERIFIED to RECOVERED when the linked probe is SENT with a verified route. It contributes no additional SENT quantity. A
confirmed alternative updates the model profile and releases the waiting
queue to the normal hourly sender. Missing or conflicting yield holds the
queue. A second worker or restart cannot select a third serial for the same
original. Apply 20261219093000_RecoveredMesRoute after MesFlowHealth to update eligible historical records and handle future recoveries.

Deploy API instances together. Older builds do not interpret additional
destinations in the discovery evidence. Preserve the shared receipt directory.
The worker can send the fresh trial on startup even outside the hourly batch.

## Automatic recovery after route verification

At startup and every 30 seconds the API checks visible, unscheduled route
failures. A later delivery must have verified the route through yield for
the same WO, process, part, line, section, group and station. Only explicit
rejections qualify. Locks, stopped routes, exhausted part quotas, ambiguous
attempts and duplicate serials prevent automatic recovery.

The worker reviews up to 100 records for one WO and process per pass.
This check uses MES test history only to exclude previously recorded serials.
Missing or invalid history leaves the failure in review. An unsuccessful
history lookup defers the WO for five minutes on that instance. The worker
rechecks eligibility under the delivery lock before queuing the original
result for the normal hourly sender. Explicitly rejected pieces always use that queue.
Look for "Previously rejected piece. Verified route found." in queued
delivery details. No additional migration is required for this worker.

## Verify

Run the integration harness with a test PostgreSQL account that can create
and remove isolated databases. The MES flow fixture uses simulated HTTP.

```powershell
dotnet build tests/Retention.Integration -c Release -p:UseAppHost=false
dotnet tests/Retention.Integration/bin/Release/net9.0/Retention.Integration.dll --check-mes-flow --check-resilience
```

The resilience suite covers a delayed unlock, interrupted preflight, one probe
after a transport outage, head-of-line contention, quota reconciliation, file
expiry and replay of the generated migration script. Run the same harness
with --group-discovery, --discovery-loop, --route-recovery, --verified-recovery,
--check-extensions and with no additional flag for the other MES scenarios.
