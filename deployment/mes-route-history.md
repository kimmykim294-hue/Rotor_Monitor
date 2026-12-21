# MES Route History

Deploy the database migration before starting the new API. Startup readiness waits for all pending migrations. Check the target connection and backup with the deployment operator. The migration uses PostgreSQL 15+ column-specific SET NULL and a short lock timeout. Schedule it when route edits are quiet. The unique index is on the plan route table, not the delivery queue.

From Rotor_Monitor_Api with the deployment connection configured, inspect pending migrations first.

    dotnet ef migrations list
    dotnet ef database update 20261219200000_MesRouteEvents

Deploy the matching API and web build. Check /health/ready. Open System Jobs > MES Route History. The four authenticated GET routes under /api/mes/routes read PostgreSQL only. The UI can open a WO directly from Queue, Failures, Delivery History and WO Yield. The list covers existing delivery plans. A WO without a plan can still have delivery totals through a direct link.

## Data and behavior

- mes_route_events.plan_id references mes_wo_plan, which supplies work_order_id, part, line and the existing smallint process code. A composite FK enforces route ownership. mes_wo_route supplies group, catalog reference, section and station. A destination edit records previous and current values so an earlier trial retains its historical station.
- Status codes are 1 confirmed, 2 pending, 3 failed. Trial events use the production event UUID for correlation across retries. Database route changes have separate event UUIDs. Timeline pages contain the latest 100 events in chronological order. History presents the newest route changes first.
- Route decisions and yield observations are diagnostic. They never authorize a resend. Ordinary verified sends do not add a trial trace. No raw HTTP bodies or authentication data are collected. Earlier decisions cannot be reconstructed if they were never recorded.
- Summary groups existing delivery states by part and process. It counts a held queue as waiting, excludes excluded NG, and separates terminal or recovered items. Current verified groups are not per-group historical totals. Last sent uses the last updated timestamp of SENT rows.
- No retention schedule changes. Events follow their plan on deletion. A deleted production result detaches the serial reference. Rolling back this migration drops event history. Export it first if it must be retained.

## Verification

Use an isolated test PostgreSQL connection for tests/Retention.Integration with --check-mes-flow. The fixture creates and removes a disposable database. Use performance/system-jobs-browser.mjs with a built web directory and --routes for the offline browser check.
