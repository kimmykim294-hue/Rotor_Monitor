# Work order completion

## Manual process closure

Apply migration `20261219160000_ManualOrderClosure` before deploying the API.
Admin and Rotor_Admin can expand an offline WO in Open Work Orders and choose Close WO.
The POST to `/work-orders/{workOrder}/complete-process` takes processType,
expectedUpdatedAt from the open-orders response and a reason in note (8–1000 characters).
Refresh after a conflict. An online assignment, recent production, a changed summary or
a concurrent MES delivery blocks closure.

The commit marks only that process MANUAL, records the actor and reason and cancels
outstanding MES deliveries (MANUAL_CANCELLED). It preserves SENT entries, attempts
and delivery history. It cannot recall requests already received by MES.
Manual closure starts the 90-day waiting period at CompletedAt. The scheduled worker
can archive details only after PurgeAfter and the configured minimum period have elapsed.
MES confirmation is not required for manually closed processes.
Daily totals are verified before deletion. Failed or interrupted batches remain due
for scheduled maintenance. Summary history follows the existing long-term policy.
A manual closure cannot be reopened through a production extension.

## Automatic completion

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
