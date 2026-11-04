# Current machine production ordering

Production results retain the machine-supplied work order, operator and `resultAt`.
The client no longer supplies `sentAt`. The API assigns authoritative server ingress
time when each request enters the ingestion service and stores it in the existing
`SentAt` and `ReceivedAt` database columns. Current work order/operator/program are
updated only when that server time is strictly newer than
`machine_states.LastProductionSentAt`.

For a batch request, all items receive the batch ingress time plus their zero-based
item index in ticks. This preserves the order in the submitted array while items are
processed concurrently. A retry with the same `eventId` returns the original record
and does not advance current production.

The nullable `LastProductionSentAt` field is added by
`TrackCurrentProductionSentAt`; existing machines initialize the marker with the
first newly accepted result after deployment. The isolated PostgreSQL check in
`performance/CalibrationChecks` covers ordering behavior; ingestion checks cover
idempotent retries and batch-safe persistence.
