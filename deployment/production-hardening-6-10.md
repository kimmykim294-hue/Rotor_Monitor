# Production hardening: audit findings 6–10

## Changes

6. Duration name/latest views select the five machines before reading their
   status history. Ranking views still aggregate the selected process to rank
   correctly. Process history reads are bounded to the selected period plus
   the last assignment preceding it. A tracking-start index supports the
   earliest-status lookup. Page results share a 15-second cache, scoped by
   Bangkok date/process/days/view/page, with bounded locks preventing duplicate
   calculations for simultaneous viewers of the same page.
7. Overview's five machine rows now contain only identity/current status/context.
   The four obsolete machine RPM/output aggregate queries are removed.
   Top 5 output retains its separate ranking query.
8. WO and machine result-history pages use cursor paging with hasMore and no
   exact total on each refresh. Pagination displays the current page without
   inventing a total page count.
9. useApiResource passes AbortSignal through its loaders to fetch. Changing
   filters/navigation disposes the old resource; late responses are ignored.
   Soft revision changes and manual reloads coalesce into one trailing request
   instead of overlapping requests or continually cancelling slow responses.
   Requests time out after 15 seconds; failed refreshes retain the last data.
10. WO provisioning uses a fixed set of 256 lock stripes. Locks are never
    removed while callers might still be waiting. Cache locking uses a separate
    stripe set, so slow upstream provisioning does not hold cache gates.
    Provision locks/cache are per API process; the existing database unique
    index still protects WO records across API instances. Rare hash collisions
    may serialize unrelated WOs, trading a bounded memory footprint for wait time.

## Deployment

Deploy the API and web together. The new additive migration is:

`20261112000200_IndexMachineStatusTrackingStart`

It adds `(MachineId, ProcessType, StartAt)` on machine_status_spans. The existing
API startup migration runner applies it. Use the normal stop/update/start
window: ordinary CREATE INDEX can block writes while the index is built.
Do not remove the existing status-span or process-change tables.

No production data rewrite or deletion is included. Status records are not
purged by this release; ranking cache misses still aggregate status spans in
the selected window. This is query reduction, not a production-capacity claim
or an hourly rollup implementation. Measure long-window ranking on staging
with representative status-change volume and simultaneous viewers.

After restart, check that duration responses contain at most five items; two
viewers requesting the same page share cached results; switching tabs/pages
requests the selected filters; WO history requests send includeTotal=false;
and navigation cancels the obsolete browser requests.

## Verification

From repository root:

```powershell
node --experimental-vm-modules --test performance/api-resource.test.mjs performance/api-request-runner.test.mjs performance/overview-stream.test.mjs performance/duration-refresh.test.mjs performance/latest-machine-state.test.mjs
node performance/average-rpm-render-checks.mjs
node performance/group-ui-checks.mjs
node performance/process-switch-ui-checks.mjs
dotnet run --project performance/DurationChecks/DurationChecks.csproj -c Release -p:UseAppHost=false
```

DurationChecks writes only session-local TEMP tables. Checks include SQL
duration correctness across process/day boundaries, shared cache under 20
simultaneous requests, absence of obsolete RPM queries and cursor COUNT,
bounded locks across 10,000 keys, and 30 waiting provision-lock callers.
Frontend tests execute the hook and request runner with controlled responses
to verify cancellation, coalescing, timeouts and stale-response rejection.
