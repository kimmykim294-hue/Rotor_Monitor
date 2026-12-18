# MES route recovery

Open **System Jobs → MES delivery failures → Fix Route**. Choose a group from current MES line information. The form uses the first eligible station per group, with the same part and process checks as delivery. The signed-in user can submit one production serial. Route code and step are informational. The MES delivery payload uses line, section, group and station.

## Eligibility

The API checks the PostgreSQL view `mes_fixable_route` for the list, preview and reservation. The view allows visible terminal routing failures with no scheduled retry and no outstanding attempt. It recognizes a limited set of delivery reasons. Keep the view and the producing messages aligned when adding failure reasons. The matching count is an estimate before barcode, quota and concurrent changes are checked.

## Processing

- Preview returns the delivery timestamp. Submitting a stale timestamp or a busy WO returns HTTP 409.
- The same PostgreSQL session lock serializes deliveries and recovery for one WO and process. No database transaction spans an MES request.
- The reservation transaction saves the draft, operator and attempt before posting. An interrupted send with uncertain acceptance requires history verification.
- Acknowledgement alone leaves the trial under verification. The worker checks the barcode, group, station, line and result. Three successful history reads without confirmation leave the delivery unverified. A history service outage leaves verification pending.
- Confirmation commits the accepted attempt, WO routing, profile revision, delivery state and eligible queue updates together. A declined trial retains its draft for review. Inspect the delivery status before acting on a lost HTTP response.
- Matching requires the same WO, process, part, line and original failure reason. The regular delivery worker retains quota and duplicate checks. The queued records wait for hourly delivery.

## Deployment and checks

Apply migration `20261216090000_MesRouteRecovery` before releasing the API. The idempotent deployment script in `deployment/update-mes-route-recovery-20261216.sql` assumes migrations through `20261215130000_AddGavAngMeasurements`. Upgrade all workers before enabling the UI so every instance knows how to verify pending trials. Rolling back the migration removes the recovery audit table.

Run the following from the repository root using local PostgreSQL with permission to create an isolated test database. The integration harness uses simulated MES responses.

```powershell
dotnet run --project tests/Retention.Integration -- --check-mes-flow --route-recovery
dotnet run --project tests/Retention.Integration -- --check-mes-flow
```

