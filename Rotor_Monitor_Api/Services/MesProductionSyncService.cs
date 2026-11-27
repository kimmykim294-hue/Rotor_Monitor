using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Services;

public sealed class MesProductionSyncService(
    RotorMonitorDbContext db, MesSessionStore sessions, IHttpClientFactory clients,
    TimeProvider timeProvider, ILogger<MesProductionSyncService> logger,
    IOptions<MesArchiveOptions> options, IOptions<RetentionOptions>? retentionOptions = null)
{
    public Task<int> SyncWorkOrderAsync(string workOrder, CancellationToken token) => SyncActiveAsync(1, token, workOrder);

    public async Task<int> SyncActiveAsync(int batchSize, CancellationToken cancellationToken, string? requestedWorkOrder = null)
    {
        // One sync per database; no transaction/row locks held during the HTTP request.
        await db.Database.OpenConnectionAsync(cancellationToken);
        var locked = false;
        try
        {
            locked = await db.Database.SqlQueryRaw<bool>("SELECT pg_try_advisory_lock(741904, 1) AS \"Value\"")
                .SingleAsync(cancellationToken);
            if (!locked) return 0;
            return await SyncBatchAsync(batchSize, cancellationToken, requestedWorkOrder);
        }
        finally
        {
            try
            {
                if (locked) await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(741904, 1)", CancellationToken.None);
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }
    }

    private async Task<int> SyncBatchAsync(int batchSize, CancellationToken token, string? requestedWorkOrder)
    {
        var now = timeProvider.GetUtcNow();
        var due = requestedWorkOrder == null ? now.AddMinutes(-Math.Max(1, options.Value.ProductionSyncMinutes)) : now.AddSeconds(-30);
        var workOrders = await db.WorkOrderGroups.Include(x => x.WorkOrderRecord).Where(g => g.GroupName != "" &&
                (requestedWorkOrder == null || g.WorkOrderRecord!.WorkOrderNumber == requestedWorkOrder) &&
                (g.MesAttemptedAt == null || g.MesAttemptedAt <= due) &&
                db.WorkOrderProcessSummaries.Include(x => x.WorkOrderRecord).Any(p => p.WorkOrderRecord!.WorkOrderNumber == g.WorkOrderRecord!.WorkOrderNumber &&
                    p.ProcessType == g.ProcessType && p.Status != "ARCHIVED"))
            .GroupBy(g => g.WorkOrderRecord!.WorkOrderNumber).OrderBy(g => g.Min(x => x.MesAttemptedAt))
            .ThenBy(g => g.Key).Select(g => g.Key).Take(Math.Clamp(batchSize, 1, 100)).ToArrayAsync(token);
        if (workOrders.Length == 0) return 0;
        var groups = await db.WorkOrderGroups.Include(x => x.WorkOrderRecord).Where(g =>
            workOrders.Contains(g.WorkOrderRecord!.WorkOrderNumber) &&
            db.WorkOrderProcessSummaries.Any(p => p.WorkOrderRefId == g.WorkOrderRefId &&
                p.ProcessType == g.ProcessType && p.Status != "ARCHIVED")).ToListAsync(token);
        string? failure = null;
        Dictionary<string, int>? rows = null;
        var session = await sessions.GetLatestActiveAsync(token);
        if (session is null) failure = "MES login required: no active session and API token.";
        else
        {
            try
            {
                using var request = new MesSyncCredentials(session.AccessToken!, session.AccessTokenExpiresAt!.Value)
                    .CreateRequest(workOrders, session.LoginResponse);
                using var response = await clients.CreateClient("MesData").SendAsync(request, token);
                if (!response.IsSuccessStatusCode) failure = $"MES sync failed (HTTP {(int)response.StatusCode}).";
                else
                {
                    using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
                    rows = Parse(document.RootElement);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { failure = "MES request timed out."; }
            catch (HttpRequestException) { failure = "MES connection failed."; }
            catch (JsonException) { failure = "MES returned an invalid response."; }
            catch (MesArchiveException e) { failure = e.Message; }
        }
        foreach (var group in groups)
        {
            // Missing/failed rows retain their last successful quantity and timestamp.
            if (session != null) group.MesAttemptedAt = now;
            if (failure != null) group.MesSyncError = failure;
            else if (group.GroupName.Length == 0) group.MesSyncError = "Production result has no group name.";
            else if (rows!.TryGetValue(RowKey(group.WorkOrderRecord!.WorkOrderNumber, group.GroupName), out var quantity))
            {
                group.MesPassQty = quantity;
                group.MesSyncedAt = timeProvider.GetUtcNow();
                group.MesSyncError = null;
            }
            else group.MesSyncError = "MES has no unambiguous quantity for this WO and group.";
        }
        // Existing detail/overview consumers retain their latest-group snapshot contract.
        var latestGroups = await ReadLatestGroupsAsync(db,workOrders,token);
        var summaries = await db.WorkOrderProcessSummaries.Include(x => x.WorkOrderRecord).Where(x => workOrders.Contains(x.WorkOrderRecord!.WorkOrderNumber)).ToListAsync(token);
        foreach (var summary in summaries)
        {
            var latest = latestGroups.FirstOrDefault(x => x.WorkOrder == summary.WorkOrderRecord!.WorkOrderNumber && x.ProcessType == summary.ProcessType && x.OperationCode == summary.OperationCode);
            var snapshot = groups.FirstOrDefault(x => x.WorkOrderRecord!.WorkOrderNumber == summary.WorkOrderRecord!.WorkOrderNumber && x.ProcessType == summary.ProcessType && x.GroupName == latest?.GroupName?.Trim().ToUpperInvariant());
            if (snapshot == null) continue;
            summary.MesGroupName = snapshot.GroupName;
            summary.MesPassQty = snapshot.MesPassQty;
            summary.MesSyncedAt = snapshot.MesSyncedAt;
            summary.MesSyncError = snapshot.MesSyncError;
        }
        await db.SaveChangesAsync(token);
        foreach (var wo in workOrders.OrderBy(x => x, StringComparer.Ordinal))
        {
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await ProductionConcurrency.LockWorkOrderAsync(db, wo, token);
            var completedAt = timeProvider.GetUtcNow();
            var purgeAfter = completedAt.AddDays(retentionOptions?.Value.CompletedWorkOrderDays ?? 90);
            // Successful measurements from THIS sync only; stale/failed MES values
            // cannot start retention. Conditional updates preserve existing deadlines.
            var changed = await db.WorkOrderProcessSummaries.Include(x => x.WorkOrderRecord).Where(p => p.WorkOrderRecord!.WorkOrderNumber == wo && p.Status == "ACTIVE" &&
                    p.MesSyncError == null && p.MesSyncedAt >= now && p.MesPassQty != null &&
                    db.WorkOrders.Any(w => w.WorkOrderNumber == p.WorkOrderRecord!.WorkOrderNumber && w.TargetQty > 0 && p.MesPassQty >= w.TargetQty))
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, "COMPLETED")
                    .SetProperty(p => p.CompletedAt, completedAt).SetProperty(p => p.PurgeAfter, purgeAfter)
                    .SetProperty(p => p.CompletionSource, "MES_TARGET_QUANTITY")
                    .SetProperty(p => p.UpdatedAt, completedAt), token);
            if (changed > 0)
                await db.WorkOrders.Where(w => w.WorkOrderNumber == wo && w.Status == "ACTIVE" &&
                        db.WorkOrderProcessSummaries.Include(x => x.WorkOrderRecord).Any(p => p.WorkOrderRecord!.WorkOrderNumber == wo && p.ProcessType == "ACTIVE_BALANCE" &&
                            p.CompletionSource == "MES_TARGET_QUANTITY" && p.CompletedAt == completedAt))
                    .ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, "COMPLETED")
                        .SetProperty(w => w.CompletedAt, completedAt).SetProperty(w => w.PurgeAfter, purgeAfter)
                        .SetProperty(w => w.UpdatedAt, completedAt), token);
            await transaction.CommitAsync(token);
        }
        logger.LogInformation("MES group sync attempted {Count} work orders; status={Status}.", workOrders.Length, failure ?? "response processed");
        return failure is null ? workOrders.Length : 0;
    }

    public sealed record LatestGroup(string WorkOrder,string ProcessType,string OperationCode,string GroupName);
    public static Task<List<LatestGroup>> ReadLatestGroupsAsync(RotorMonitorDbContext db,string[] workOrders,CancellationToken token)=>
        db.Database.SqlQuery<LatestGroup>($"""
            SELECT w."WorkOrderNumber" AS "WorkOrder",
                CASE p."ProcessType" WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END AS "ProcessType",
                p."OperationCode",e."GroupName"
            FROM work_order_process_summaries p
            JOIN work_orders w ON w."Id"=p."WorkOrderRefId"
            CROSS JOIN LATERAL (
                SELECT r."GroupName" FROM production_result_events r
                WHERE r."WorkOrderRefId"=p."WorkOrderRefId" AND r."ProcessType"=p."ProcessType" AND r."OperationCode"=p."OperationCode"
                    AND r."Disposition"=1 AND r."GroupName" IS NOT NULL
                ORDER BY r."ResultAt" DESC,r."Id" DESC LIMIT 1
            ) e WHERE w."WorkOrderNumber"=ANY({workOrders})
            """).ToListAsync(token);

    internal static Dictionary<string, int> Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            (root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False) ||
            !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new MesArchiveException("MES returned an unsuccessful or invalid response.");
        var rows = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !TryString(item, "mo_NUMBER", out var wo) ||
                !TryString(item, "group_NAME", out var group)) continue;
            var key = RowKey(wo, group);
            if (!TryString(item, "pass_QTY", out var text) || !int.TryParse(text, out var quantity) || quantity < 0)
            { ambiguous.Add(key); continue; }
            if (rows.TryGetValue(key, out var previous) && previous != quantity) ambiguous.Add(key);
            else rows[key] = quantity;
        }
        foreach (var key in ambiguous) rows.Remove(key);
        return rows;
    }

    private static bool TryString(JsonElement item, string name, out string value)
    {
        value = "";
        if (!item.TryGetProperty(name, out var property)) return false;
        value = property.ValueKind == JsonValueKind.String ? property.GetString()?.Trim() ?? "" : property.ToString();
        return value.Length > 0;
    }
    private static string RowKey(string wo, string group) => $"{wo.Trim()}\u001f{group.Trim()}";
}
