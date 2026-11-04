# Work order completion

Existing result ingestion completes a work order when ActualQty >= TargetQty.
A fresh heartbeat can also complete the machine's current work order when its
normalized status is ERROR (ALARM alias) and its trimmed message is exactly
`Target Reached (Full)`, compared case-insensitively.

This completes the entire current WO, including when multiple machines share
that WO. Actual and Target quantities are preserved. CompletedAt is server time;
PurgeAfter uses the existing CompletedWorkOrderDays retention setting. Repeated
alarms do not reset either date. Retention still runs on its existing schedule.

Only ACTIVE orders are changed. No historical alarms are backfilled. Send a new
heartbeat after deployment. A completion-triggering heartbeat must match the
latest persisted heartbeat, be no more than two minutes old or one minute in
the future, and have no newer production result on the machine. Missing current
WO, replaced alarms, completed and archived WOs are ignored for completion.

Heartbeat does not carry a WO identifier; association uses CurrentWorkOrder under
the same machine/WO locks as ingestion. The machine must send accurate timestamps
and clear its old alarm when changing jobs. Actual quantities are never inflated
to simulate a full order.
