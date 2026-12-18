# CALCULATE heartbeat requests

Alarm, Maintenance and CALCULATE now share the implementation described in
[STATUS_STATISTICS.md](STATUS_STATISTICS.md). The UI uses the generic
`status-statistics` endpoint; `calibration-statistics` remains compatible.
`UnifyMachineStatusStatistics` renames the history table to `machine_status_events`
without losing existing CALCULATE data. Apply that migration with the new API.

The canonical spelling is CALCULATE. Legacy CALCULAT input and stored states are
treated as the same status, so upgrading the spelling does not add a request.

Send `status: "CALCULATE"` to the existing `POST /machines/heartbeat` endpoint,
with required macAddress and optional machineName and message fields. The API assigns the UTC
timestamp when the request arrives; clients do not send occurredAt. The message is
displayed as the request reason. No new permissions or manual UI action.

An accepted transition from any other persisted status (or no state) into CALCULATE
increments `machines.CalibrationRequestCount` and sets `LastCalibrationRequestedAt`
to the server ingress time. Consecutive CALCULATE heartbeats and message changes do
not increment the count. A display-only
offline timeout does not end an episode; an accepted non-CALCULATE heartbeat does.
Heartbeat state and counter updates are committed atomically under the same machine
advisory lock used by result ingestion. CALCULATE does not complete work orders.

These are lifetime request counts, NOT completed calibrations. Statistics start at
zero on migration; no historical requests are inferred. They are stored on machines,
independent of work order retention, and exposed in machine list/detail responses.
The UI shows purple CALCULATE status, filters, totals, request reason, per-machine
request count. The detail page has a CALCULATE tab: the statistics component is
mounted only while selected and calls only
`GET /machines/{machineId}/calibration-statistics?days=1|7|30`.
Its own period controls do not reload production data. Statistics load on tab mount,
period change, or an explicit Refresh/Retry only; heartbeat and production events
do not refetch them. Existing machine status and production updates continue as normal.
Closing the tab or changing period aborts outstanding statistics requests. Requests
time out after 15 seconds; late responses cannot replace the selected period. Manual
refresh retains the existing graph, including on failure, with an error indicator.
The machine dashboard itself no longer refetches merely because a heartbeat arrived.

`AddCalibrationRequestHistory` adds `calibration_request_events`. Each accepted
new request saves its machine ID, server occurrence/receipt time and message in the same
transaction as the heartbeat and lifetime counter. No historical totals are backfilled.
History is independent of WO retention. The endpoint groups on the database server
using Asia/Bangkok, then zero-fills hourly (Today) or daily (7/30 days) buckets.
Ranges include the start, exclude the response's `to`, and end at server time.
The API uses the existing authenticated machine-read access, not a new edit permission.

Deploy the API migrations `AddCalibrationRequestStatistics` and
`AddCalibrationRequestHistory` before using the new
code against an existing database (normal application startup applies migrations).
Build and deploy the frontend too. No live database migration is performed by the
integration checks: `dotnet run --project performance/CalibrationChecks -c Release`.
The checks require ConnectionStrings__RotorMonitor and create only session-local
empty temporary tables based on the existing schema.
