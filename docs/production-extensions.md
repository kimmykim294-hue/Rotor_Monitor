# Production extensions

Each work order, process and part has one shared PASS allowance across machines. Use the registered machine ID shown in Machine Traceability Log (12 hexadecimal MAC digits). The machine must already have production history for that part. The machine endpoint follows the same optional bearer policy as production ingestion. A supplied ID alone cannot authenticate a device. Restrict ingress to trusted machines.

## Machine integration

When the part reaches its confirmed target, obtain an explicit decision from the operator before requesting extra production. Never request an extension automatically on a full response.

`POST /work-orders/production-extension`

```json
{
  "workOrder": "36226017896",
  "processType": "ACTIVE_BALANCE",
  "partNo": "3816968500M",
  "macAddress": "001A2B3C4D5E",
  "additionalQty": 200,
  "requestId": "d508526f-1e1a-43c0-ac1c-83fbed32ebe7"
}
```

Use the same `macAddress` as the heartbeat and production result. The server checks the normalized MAC against production history for the requested WO, process and part. A machine name such as `MC-9999` cannot identify the device. Clients that previously used `machineId` must send `macAddress` instead. A missing or invalid `macAddress` returns HTTP 400. Login-ID-only approvals, where enabled, also require the MAC.

Use `AUTO_INSERT_MAGNET_RUBBER` for Insert. Generate a fresh UUID for each decision and reuse it for retries. The machine may omit the UUID if it cannot provide one. The server generates it in this case.

| Response | Action |
|---|---|
| 200 EXTENSION_APPROVED | Resume normal single or batch submissions within the shared allowance. |
| 409 EXTENSION_ALREADY_EXISTS | Read additionalQty, allowedQty, currentPassQty and remainingQty. Resume only if canContinueProduction is true. If adminRequired is true, request admin approval or switch WO. |
| Other 400 or 409 | Check the error, registered machine, part, process, target and archive status. |

Keep the original result event ID when retrying an unaccepted piece. Continue using `POST /production-results` and `POST /production-results/batch`. Only the latest PASS per serial consumes capacity. An extension records its number on each production event accepted during that allocation, including FAIL and NG. The original plan quantity stays unchanged.

## Administrator

In WO Yield, search for the WO and open Extension history on the correct process and part. After the previous allocation fills, enter the additional PASS quantity and reason. The web UI uses an Admin or Rotor_Admin token and records the actor from the token.

Machine clients may call the same POST without an Authorization header when `ProductionExtensions:AllowLoginIdOnly` is enabled in appsettings.json. Supply `loginID` from Admin_PERMISSION or Role_PERMISSION, the machine MAC with matching production history, and a reason. A rejected bearer token returns 401. An authenticated non-admin returns 403. The history GET still requires an admin token.

```json
{
  "workOrder": "36226017896",
  "processType": "ACTIVE_BALANCE",
  "partNo": "3816968500M",
  "additionalQty": 50,
  "macAddress": "001A2B3C4D5E",
  "loginID": "YOUR_EMPLOYEE_ID",
  "reason": "Replacement pieces",
  "requestId": "db03900d-f61a-40b1-92fe-8626bcc02b29"
}
```

The shared machine settings expose employee IDs. A submitted ID does not prove who is using it. Limit this mode to trusted machine networks. Set `ProductionExtensions__AllowLoginIdOnly=false` to require admin tokens again.

Use `POST /admin/work-orders/production-extension` with workOrder, processType, partNo, additionalQty, reason and a new requestId. Keep the same requestId when retrying a submission. Use GET on the same path with workOrder, processType and partNo query parameters for the approval history.

## MES and retention

MES_FULL and MES_CLOSED stop delivery to the affected group for that WO, process and part. These statuses count as terminal for retention and are excluded from Sent totals. Temporary LINE AND MODEL LOCKED responses still pause the WO and process until the next hourly retry. Unknown delivery outcomes require verification.

An extension reopens the process and clears its retention deadline. The next deadline follows production completion and final required MES outcomes. Archiving prevents further extensions. The extension history follows the existing work order lifetime. Downgrade is blocked when extension or route stop records exist.
