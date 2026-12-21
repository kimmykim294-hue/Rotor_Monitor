# Rotor Monitor API

ASP.NET Core API for machine-result ingestion and dashboard summaries.

For separate Dev/Production settings, Task Scheduler deployment and Admin-only
production Swagger, see [deployment instructions](../deployment/README.md).

MES send reservations are persisted in PostgreSQL. See [database dispatch](../deployment/database-mes-dispatch.md) before upgrading.

## Project structure

Each module registers its services in its own module file. Hosted services start in the order defined by ServiceCollectionExtensions. Shared EF mappings and migrations remain in Data.

```text
Endpoints/    HTTP routes only; receives requests and returns responses
Production/       Validation, Ingestion, Aggregation
MES/              Clients, Routing, Delivery, Verification, Recovery
Planning/         Synchronization, Preparation, WorkOrderStatus
Monitoring/       Dashboard, Health, SystemJobs
Infrastructure/   Database, BackgroundJobs, Realtime
Contracts/    request/response payload contracts
Domain/       database entities, one entity per file
Data/         EF Core DbContext and PostgreSQL migrations
Options/      settings bound from appsettings or environment variables
Extensions/   application registration and middleware setup
```

`Program.cs` is intentionally kept as the composition root only. New feature
logic should be placed in its own service and endpoint file rather than added
directly to `Program.cs`.

## Local setup

1. Create a PostgreSQL database named `rotor_monitor`.
2. Set the connection string without writing a production password into source control:

   ```powershell
   $env:ConnectionStrings__RotorMonitor = 'Host=localhost;Port=5432;Database=rotor_monitor;Username=rotor_app;Password=YOUR_PASSWORD;Maximum Pool Size=128'
   ```

   For a persistent Windows Server setting, run PowerShell as Administrator once:

   ```powershell
   [Environment]::SetEnvironmentVariable(
     'ConnectionStrings__RotorMonitor',
     'Host=localhost;Port=5432;Database=rotor_monitor;Username=rotor_app;Password=YOUR_PASSWORD;Maximum Pool Size=128',
     'Machine')
   ```

   Restart the API service after changing this value. Never commit the real password.

3. Apply and run:

   ```powershell
   dotnet ef database update
   dotnet run
   ```

When the first machine result for a WO arrives, the API checks the local database.
If the WO is missing, it calls
`GET http://10.204.212.28:5207/mes/tdc/get-mo-info?moNumber={workOrder}&moType=0`
once before saving the result. It maps `description.Mo` to the WO number,
`description.Model` to `model`, and `description["Target Qty"]` to `targetQty`.
Later results use the local WO record and do not call the upstream API again.

## Main endpoints

Overview supports `GET /dashboard/overview?days=1|7|30` (default 1).
Periods include today and the preceding calendar days in UTC. All production
metrics and recent activity use this period; machine availability remains live.
The chart groups attempts hourly for today and daily for 7/30 days.
PASS/FAIL cards count attempts, including retests; successful output counts
latest passing WO/SN records. Before retention removes serial-level events, the
worker writes compact daily summaries grouped by date, machine, and work order.
Overview combines retained events with these archived summaries, keeping 7/30-day
KPIs and charts available without retaining every serial-level record.

WO-full/closed and line-lock failures are stored as operational events, not
production attempts. They do not change WO output, latest serial state, shift
totals, or production charts. One persistent production issue is open per
machine/WO/category; repeated packets increment its occurrence count. A new
production result for the same serial on the same machine under another WO
starts a five-minute verification period. A newer rejection reopens the issue.
Issue transitions are audited in `production_issue_actions`. Operational raw
events are retained for `Retention:OperationalEventDays` (default 30); issue
snapshots and actions remain available after raw events are purged. Previously
stored results are not automatically reclassified by the migration.

- `POST /work-orders` (manual/admin fallback)
- `POST /production-results`
- `POST /production-results/batch`
- `POST /machines/heartbeat`
- `GET /machines`
- `GET /machines/{machineId}`
- `GET /work-orders/{workOrder}`
- `GET /work-orders/{workOrder}/results`
- `GET /production-results/{eventId}`
- `GET /machines/{machineId}/results`
- `GET /machines/{machineId}/production-history?page=1&pageSize=20`
- `GET /dashboard/overview`
- `GET /dashboard/machines?from={utc}&to={utc}`
- `GET /dashboard/production-output?from={utc}&to={utc}&bucket=hour|day`
- `GET /machines/{machineId}/summary?from={utc}&to={utc}`

Result-history endpoints support `page`, `pageSize`, `cursor`, `includeTotal`, `from`, `to`, `result`,
`serialNumber`, `workOrder`, `macAddress`, and `shift`. Exact totals are opt-in with
`includeTotal=true`; normal UI paging uses `nextCursor` to avoid full counts and deep
offset scans. `pageSize` is limited to
100 records. All date filters must be UTC timestamps ending with `Z`.

Production and dashboard endpoints accept `processType=ACTIVE_BALANCE` or
`processType=AUTO_INSERT_MAGNET_RUBBER`. Result uniqueness and WO counters are
scoped by process and operation, so the same serial can pass through both stages.
Clients send `resultAt` as the UTC time when production completed. Do not send
`sentAt`: both single and batch ingestion assign ordering/receipt time from the API
server when the request enters the system.

`GET /dashboard/overview` is the page-level production dashboard endpoint. It
returns only the fields rendered by the Overview page: production KPIs, compact
machine cards, hourly production output, and the four most recent activities. The
Overview page makes only one HTTP request per refresh.

## Machine heartbeat

Send one heartbeat every 30 seconds while the machine application is running:

```json
{
  "machineName": "BAL-DS1",
  "macAddress": "00-1A-2B-3C-4D-5E",
  "status": "RUN",
  "processType": "ACTIVE_BALANCE"
}
```

The heartbeat timestamp is assigned by the API when the request arrives. Machine
clients must not send `occurredAt`.

Allowed machine statuses are `ONLINE`, `OFFLINE`, `IDLE`, `MAINTENANCE`, and `ALARM`.
The legacy aliases `RUN`, `STANDBY`, and `ERROR` are also accepted. A machine
whose heartbeat is more than two minutes old is reported as `OFFLINE`.
The common machine-side misspelling `IDEL` is accepted as `IDLE`.

All client-supplied result timestamps must be UTC ISO 8601 values ending with `Z`. The backend stores
and returns timestamps in UTC. Shift calculation converts `resultAt` internally
to the configured plant timezone (`Asia/Bangkok`) before applying the Day/Night schedule.

Use `Rotor_Monitor_Api.http` to register a WO and send a sample result. The current
shift gaps (`07:10-07:40` and `19:10-19:40`) are deliberately returned as
`UNASSIGNED` until the production rule is confirmed.

## LAN URLs

The API listens on every network interface at port `5098`:

```text
Swagger: http://10.204.36.3:5098/swagger
OpenAPI: http://10.204.36.3:5098/swagger/v1/swagger.json
API:     http://10.204.36.3:5098
```

The Vite frontend listens on every interface at port `5174`:

```text
http://10.204.36.3:5174
```

The machine running the applications must actually own `10.204.36.3`, and its
firewall must allow inbound TCP ports `5174` and `5098`.

The configured MES Work Order endpoint does not require an authentication header.

## Realtime dashboard

SignalR clients connect to `/hubs/dashboard`. The server broadcasts
`ProductionResultReceived`, `MachineStateChanged`, and `WorkOrderCompleted` after the
related database transaction succeeds. Detail pages refetch the relevant REST
summary after receiving an event.

Overview uses a separate snapshot subscription on the same authenticated connection:
`SubscribeOverview(days)` accepts only 1, 7, or 30; `UnsubscribeOverview()` stops it.
One connection subscribes to at most one period. Hidden tabs unsubscribe and visible
tabs/reconnected clients subscribe again. Disconnects automatically remove viewers.

On this **single API instance**, `OverviewBroadcastWorker` computes each subscribed
period once per 5-second round, regardless of viewer count. With no viewers it does
no Overview database work. Rounds do not overlap. It emits `OverviewSnapshot`
(`days`, `version`, `generatedAt`, `data`) when data changes, or a small
`OverviewChecked` liveness message when unchanged. Only the moving `period.to`
timestamp is excluded from change detection. First subscriptions reuse a fresh
snapshot or wait for the next round. Time-based state (heartbeat expiry, plant day
rollover), retention and issue resolution are reconciled without client polling.

Normal Overview operation makes no periodic REST requests. If snapshots/checks stop
for 20 seconds, or SignalR cannot connect, clients use a single-flight HTTP fallback
every 30–40 seconds with jitter and a 15-second timeout. HTTP also reuses fresh shared
snapshots. New pushes supersede in-flight HTTP responses; period switches and hidden
tabs ignore/abort obsolete requests. The client retries exhausted SignalR reconnects.

Deploy the API and web changes together; restart the API and deploy the built web
assets (not the Vite development server). Reverse proxies must support WebSocket
upgrades and an idle timeout greater than SignalR's keepalive interval. Multiple
API replicas require a different shared subscription/cache/backplane design.

## Automatic machine registration

The first balance result or heartbeat from a new `macAddress` automatically creates
its Machine Master record. MAC address is the stable identity used by results,
states, histories, summaries, and issues. Send `machine.macAddress` and
`machine.machineName` for single and batch results. Heartbeats require
`macAddress` and `status`. An optional `machineName` updates the display name.
Heartbeat requests ignore `machineId`. The heartbeat response returns the normalized `macAddress`.
Machine extensions require `macAddress` at the top level. Result history returns
`macAddress` on list rows and `machine.macAddress` in event details.
Existing URL parameters, filters and other response fields named `machineId` use
the normalized MAC (for example `001A2B3C4D5E`). MAC values are normalized, so
common colon, hyphen, and letter-case differences resolve to the same machine.
Later results update its metadata and `lastSeenAt`; blank metadata does not overwrite
an existing value. A heartbeat received before the first result creates a minimal
record, which is enriched when a balance result later arrives.
Each accepted balance result also updates `machine_states.CurrentWorkOrder`.
Machine program metadata is no longer accepted by the production-results endpoint.
Existing heartbeat status and timestamp values are not overwritten by a result.
