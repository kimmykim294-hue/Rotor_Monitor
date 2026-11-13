# Application-wide hardening: Balance and Insert

This pass extends the earlier findings 1–10 across the application. The same
loading/cancellation rules and process boundaries apply to both
ACTIVE_BALANCE and AUTO_INSERT_MAGNET_RUBBER.

## Coverage

| Area | Behavior |
| --- | --- |
| Overview | Both processes subscribe to process+period SignalR groups; snapshots/checks carry processType and cannot update the other process. Shared computation/cache is bounded to six scopes. Slow scopes run with bounded parallelism. HTTP remains the bounded fallback for either process. |
| Duration | Current page only, shared 15-second page cache, visible-only 30-second refresh, timeout/cancellation, process-aware status duration. |
| Machines and WO directory | Shared visible-only polling with a fresh abort signal per request and a 15-second timeout. Navigation cancels old requests; retained data survives transient refresh failures. |
| Machine detail/directory metrics | UI opts into summary=true for live whole-plant-day windows. Hourly and archived summaries provide weighted totals/averages for the selected machines and process. A latest-row index lookup supplies retained last-result time. Arbitrary partial-day/API requests retain the raw exact-window path. |
| Machine history, result history, Trace | Scoped requests, cursor paging where available, cancellation on changed filters, and coalesced revision refreshes. |
| Query WO | Intentionally shows both process summaries for the requested WO. Record requests are scoped to the selected process. Query-string-only navigation changes the selected WO. |
| Retention | Routes and requests support both processes. Summary counts and rows share a RepeatableRead snapshot. |
| Production Issues | Both processes have the page. New incidents carry process identity; correction evidence cannot cross processes. Acknowledge/resolve use the ingestion machine lock, and optimistic stale-display checks remain in place. |
| MES Archive | Lazy, cancellable scope/search requests; changing WO resets the panel; changing scope cancels obsolete searches. Remote searches have a 45-second client timeout. |
| MES sync | Latest group is read using one indexed lateral top-row query per stored WO/process/operation scope rather than a window/group scan of all its results. |
| WO updates | Manual upsert uses the same database WO transaction lock as ingestion. Existing provisioning uniqueness protection remains. |
| Session | Transient profile-check failures show Retry rather than signing the user out. An old request's 401 cannot clear a newer token. |
| Result detail | Balance retains balance measurements; Insert shows its production/cycle details without empty Balance-only measurement groups. |

## Deployment

Deploy API and frontend together and reload existing browser tabs. The hub's
SubscribeOverview invocation now includes processType; old open tabs should
be reloaded to receive the new protocol.

The additive migration for this pass is
20261112000300_ScopeProductionIssuesByProcess. The earlier
20261112000200_IndexMachineStatusTrackingStart is also required if not yet
applied. API startup applies pending migrations. Use the normal stop/update/start
window and database backup procedure.

The issue migration adds a nullable process field and restores it from retained
source events where available. For legacy incidents whose source was already
purged, process identity remains unknown; listing follows current machine
assignment rather than inventing historical identity. New incidents store their
original process even after the machine moves.

No old production history is rewritten, deleted, or fabricated by this pass.
Live whole-day summary reads follow the same bucket semantics as Overview;
summary=true is opt-in. Existing API consumers without that flag keep their
exact raw-event range behavior. Retained raw last-result time can be absent
after archival even when permanent summary totals remain.

## Verification and release checks

```powershell
node --experimental-vm-modules --test performance/api-session.test.mjs performance/api-resource.test.mjs performance/api-request-runner.test.mjs performance/overview-stream.test.mjs performance/duration-refresh.test.mjs performance/latest-machine-state.test.mjs performance/routing.test.mjs
node performance/group-ui-checks.mjs
node performance/process-switch-ui-checks.mjs
node performance/group-render-checks.mjs
node performance/average-rpm-render-checks.mjs
node performance/calibration-ui-checks.mjs
dotnet run --project performance/DurationChecks/DurationChecks.csproj -c Release -p:UseAppHost=false
dotnet run --project performance/OverviewStreamChecks/OverviewStreamChecks.csproj -c Release -p:UseAppHost=false
```

DurationChecks uses only session-local temporary tables for test writes. It
exercises both process issue identities, correction isolation, mutation lock
ordering, weighted metrics, archive summaries and exact partial-window fallback.
OverviewStreamChecks validates shared subscriptions and separate process groups.
Browser tests cover Insert push isolation, cancellation, coalescing, timeout,
WO query navigation and process-appropriate result detail.

After deployment, open both processes in separate browser tabs. Confirm LIVE
updates stay in their process, each page requests its selected filters, hidden
directory tabs stop polling, and switching WO/process cancels obsolete requests.
Exercise acknowledge/resolve and partial-batch retries on staging. Run a
representative concurrent ingestion/viewer load before using these checks as a
capacity acceptance criterion. This pass does not establish a zero-bug or
400,000-results-per-day production performance guarantee.
