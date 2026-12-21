using RotorMonitor.Api.Production.Services;
using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Validation;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed partial class DashboardQueryService
{
    private sealed record RunningPart(long OrderId, string PartNo, int? PlanQty, short LookupStatus,
        int PassQty, int AdditionalQty);
    private sealed record TargetRow(long Id, string Wo, string Part, int? Qty, string? Error);
    private sealed record TargetOrder(long Id, string Wo);

    private async Task<(Dictionary<(string, string), int> Values, Dictionary<string, string> Errors)> LoadCardTargetsAsync(
        (string Wo, string Part)[] keys, CancellationToken token)
    {
        if (keys.Length == 0) return (new(), new());
        var normalized = keys.Select(x => (x.Wo, Part: PartTargetProgress.Normalize(x.Part))).Distinct().ToArray();
        var orders = normalized.Select(x => x.Wo).Distinct().ToArray();
        var parts = normalized.Select(x => x.Part).Distinct().ToArray();
        // Read and resolve targets outside the dashboard's repeatable-read snapshot.
        using var scope = db.Database.CurrentTransaction == null ? null : scopes?.CreateScope();
        var targetDb = scope?.ServiceProvider.GetRequiredService<RotorMonitorDbContext>() ?? db;
        if (targetDb.Database.CurrentTransaction == null)
        {
            // Existing cards may show results received before targets were tracked.
            foreach (var key in normalized)
                await targetDb.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO work_order_part_targets(work_order_id,part_no,first_result_at)
                    SELECT "Id",{key.Part},now() FROM work_orders WHERE "WorkOrderNumber"={key.Wo}
                    ON CONFLICT DO NOTHING
                    """, token);
            await ResolvePendingPartTargetsAsync(targetDb, orders, token);
        }
        var rows = await targetDb.Database.SqlQuery<TargetRow>($"""
            SELECT w."Id" AS "Id",w."WorkOrderNumber" AS "Wo",p.part_no AS "Part",
                p.plan_qty AS "Qty",p.last_lookup_error AS "Error"
            FROM work_order_part_targets p JOIN work_orders w ON w."Id"=p.work_order_id
            WHERE w."WorkOrderNumber"=ANY({orders}) AND p.part_no=ANY({parts})
            """).ToArrayAsync(token);
        return (rows.Where(x => x.Qty.HasValue).ToDictionary(x => (x.Wo, x.Part), x => x.Qty!.Value),
            rows.Where(x => x.Error != null).GroupBy(x => x.Wo).ToDictionary(x => x.Key, x => x.First().Error!));
    }

    private async Task ResolvePendingPartTargetsAsync(RotorMonitorDbContext targetDb, string[] orders, CancellationToken token)
    {
        var context = httpContext?.HttpContext;
        if (clients == null || context?.User.Identity?.IsAuthenticated != true ||
            !System.Net.Http.Headers.AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var authorization) ||
            !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(authorization.Parameter)) return;
        var due = await targetDb.Database.SqlQuery<TargetOrder>($"""
            SELECT w."Id" AS "Id",w."WorkOrderNumber" AS "Wo"
            FROM work_orders w JOIN work_order_part_targets p ON p.work_order_id=w."Id"
            WHERE p.lookup_status={(short)PartTargetLookupStatus.Pending} AND (p.next_retry_at IS NULL OR p.next_retry_at <= now())
                AND (cardinality({orders})=0 OR w."WorkOrderNumber"=ANY({orders}))
            GROUP BY w."Id",w."WorkOrderNumber" ORDER BY min(p.first_result_at) LIMIT 8
            """).ToArrayAsync(token);
        if (due.Length == 0) return;
        using var client = clients.CreateClient("MesData");
        foreach (var order in due)
        {
            // Claim due rows before the HTTP call so concurrent dashboard requests do not repeat it.
            var claimed = await targetDb.Database.SqlQuery<string>($"""
                UPDATE work_order_part_targets SET next_retry_at=now()+interval '1 minute'
                WHERE work_order_id={order.Id} AND lookup_status={(short)PartTargetLookupStatus.Pending}
                  AND (next_retry_at IS NULL OR next_retry_at<=now()) RETURNING part_no AS "Value"
                """).ToListAsync(token);
            if (claimed.Count == 0) continue;
            var values = new Dictionary<string, int>();
            string? error = null;
            var catalogComplete = false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"workorder/{Uri.EscapeDataString(order.Wo)}/detail");
                request.Headers.Authorization = authorization;
                using var response = await client.SendAsync(request, timeout.Token);
                if (!response.IsSuccessStatusCode) error = $"WO detail: HTTP {(int)response.StatusCode}";
                else
                {
                    using var doc = await System.Text.Json.JsonDocument.ParseAsync(
                        await response.Content.ReadAsStreamAsync(timeout.Token), cancellationToken: timeout.Token);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("data", out var data)) root = data;
                    if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("items", out var items) ||
                        items.ValueKind != System.Text.Json.JsonValueKind.Array) error = "WO detail response has no items array";
                    else
                    {
                        var groups = items.EnumerateArray().Where(x => x.ValueKind == System.Text.Json.JsonValueKind.Object &&
                            x.TryGetProperty("partNo", out var number) && number.ValueKind == System.Text.Json.JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(number.GetString()))
                            .GroupBy(x => PartTargetProgress.Normalize(x.GetProperty("partNo").GetString()!)).ToArray();
                        foreach (var group in groups)
                        {
                            var plans = group.Select(x => x.TryGetProperty("planQty", out var value) &&
                                TryReadPlanQty(value, out var qty) ? qty : -1).Distinct().ToArray();
                            if (plans.Length == 1 && plans[0] >= 0) values[group.Key] = plans[0];
                        }
                        catalogComplete = groups.Length > 0 && values.Count == groups.Length;
                        if (!catalogComplete) error = "WO detail contains a Part No without one valid planQty";
                    }
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
            {
                error = "Could not read WO detail";
                logger?.LogWarning(ex, "Could not load WO detail for {WorkOrder}.", order.Wo);
            }
            await using var tx = await targetDb.Database.BeginTransactionAsync(token);
            await ProductionConcurrency.LockWorkOrderAsync(targetDb, order.Wo, token);
            var completed = new List<(string Process, int ActualQty, DateTimeOffset CompletedAt)>();
            if (catalogComplete)
            {
                foreach (var item in values)
                    await targetDb.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO work_order_part_targets(work_order_id,part_no,plan_qty,first_result_at,resolved_at,lookup_status)
                        VALUES ({order.Id},{item.Key},{item.Value},now(),now(),{(short)PartTargetLookupStatus.Ready})
                        ON CONFLICT(work_order_id,part_no) DO UPDATE SET plan_qty=EXCLUDED.plan_qty,
                            resolved_at=EXCLUDED.resolved_at,lookup_status=EXCLUDED.lookup_status,
                            last_lookup_error=NULL,next_retry_at=NULL
                        """, token);
                await targetDb.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO work_order_part_catalogs(work_order_id,loaded_at,part_count)
                    VALUES ({order.Id},now(),{values.Count})
                    ON CONFLICT(work_order_id) DO UPDATE SET loaded_at=EXCLUDED.loaded_at,part_count=EXCLUDED.part_count
                    """, token);
                var processes = await targetDb.WorkOrderProcessSummaries.AsNoTracking()
                    .Where(x => x.WorkOrderRefId == order.Id && x.Status == "ACTIVE")
                    .Select(x => x.ProcessType).ToArrayAsync(token);
                foreach (var process in processes)
                {
                    var completedAt = timeProvider.GetUtcNow();
                    var completedRetentionDays = retentionOptions?.Value.CompletedWorkOrderDays ?? RetentionOptions.MinimumCompletedWorkOrderDays;
                    if (!await PartTargetProgress.CompleteProcessWhenCatalogReachedAsync(targetDb, order.Id, process,
                            completedAt, completedRetentionDays, token)) continue;
                    var actualQty = await targetDb.WorkOrderProcessSummaries.AsNoTracking()
                        .Where(x => x.WorkOrderRefId == order.Id && x.ProcessType == process)
                        .Select(x => x.CurrentPassQty).SingleAsync(token);
                    completed.Add((process, actualQty, completedAt));
                    if (process == ProductionProcesses.ActiveBalance)
                        await targetDb.WorkOrders.Where(x => x.Id == order.Id && x.Status == "ACTIVE")
                            .ExecuteUpdateAsync(setters => setters
                                .SetProperty(x => x.Status, "COMPLETED")
                                .SetProperty(x => x.CompletedAt, completedAt)
                                .SetProperty(x => x.PurgeAfter, completedAt.AddDays(completedRetentionDays))
                                .SetProperty(x => x.UpdatedAt, completedAt), token);
                }
            }
            foreach (var part in claimed)
            {
                int? qty = values.TryGetValue(part, out var found) ? found : null;
                var status = qty.HasValue ? PartTargetLookupStatus.Ready :
                    error == null ? PartTargetLookupStatus.NeedsReview : PartTargetLookupStatus.Pending;
                var reason = qty.HasValue ? null : error ?? "No valid planQty for this Part No in WO detail";
                await targetDb.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE work_order_part_targets SET plan_qty={qty},lookup_status={(short)status},last_lookup_error={reason},
                        resolved_at=CASE WHEN {qty}::integer IS NOT NULL THEN now() ELSE NULL END
                    WHERE work_order_id={order.Id} AND part_no={part} AND lookup_status={(short)PartTargetLookupStatus.Pending}
                    """, token);
            }
            await tx.CommitAsync(token);
            foreach (var item in completed)
                if (completionNotifier is not null)
                    await completionNotifier.NotifyAsync(order.Wo, item.Process, item.ActualQty, item.CompletedAt, token);
        }
    }

    private static bool TryReadPlanQty(System.Text.Json.JsonElement value, out int qty)
    {
        qty = 0;
        if (!decimal.TryParse(value.ToString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var number) ||
            number < 0 || number > int.MaxValue || decimal.Truncate(number) != number) return false;
        qty = (int)number;
        return true;
    }
}
