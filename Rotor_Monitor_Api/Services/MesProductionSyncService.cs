using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Services;

public sealed class MesProductionSyncService(
    RotorMonitorDbContext db,
    MesSessionStore sessions,
    IHttpClientFactory clients,
    TimeProvider timeProvider,
    ILogger<MesProductionSyncService> logger)
{
    public async Task<int> SyncActiveAsync(int batchSize, CancellationToken cancellationToken)
    {
        var session = await sessions.GetLatestActiveAsync(cancellationToken);
        if (session is null)
        {
            logger.LogWarning("MES production synchronization skipped: no active MES session with an unexpired API bearer token. Sign in again to establish sync credentials.");
            return 0;
        }
        var staleBefore = timeProvider.GetUtcNow().AddMinutes(-9);
        var summaries = await db.WorkOrderProcessSummaries.Where(x => x.Status == "ACTIVE" &&
                (x.MesSyncedAt == null || x.MesSyncedAt < staleBefore))
            .OrderBy(x => x.MesSyncedAt).Take(batchSize).ToListAsync(cancellationToken);
        if (summaries.Count == 0) return 0;

        var keys = summaries.Select(x => new { x.WorkOrder, x.ProcessType, x.OperationCode }).ToList();
        var workOrders = keys.Select(x => x.WorkOrder).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var latestGroups = await db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.Disposition == "PRODUCTION" && workOrders.Contains(x.WorkOrder) && x.GroupName != null)
            .GroupBy(x => new { x.WorkOrder, x.ProcessType, x.OperationCode })
            .Select(group => group.OrderByDescending(x => x.ResultAt).ThenByDescending(x => x.Id)
                .Select(x => new { x.WorkOrder, x.ProcessType, x.OperationCode, x.GroupName }).First())
            .ToListAsync(cancellationToken);
        var groupByProcess = latestGroups.ToDictionary(
            x => ProcessKey(x.WorkOrder, x.ProcessType, x.OperationCode), x => x.GroupName!, StringComparer.OrdinalIgnoreCase);

        using var request = new MesSyncCredentials(session.AccessToken!, session.AccessTokenExpiresAt!.Value)
            .CreateRequest(workOrders, session.LoginResponse);
        using var response = await clients.CreateClient("MesData").SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            // A bearer/permission rejection does not prove the MES session itself is invalid.
            foreach (var summary in summaries)
                summary.MesSyncError = $"MES rejected production synchronization (HTTP {(int)response.StatusCode}).";
            await db.SaveChangesAsync(cancellationToken);
            throw new MesArchiveException($"MES rejected production synchronization (HTTP {(int)response.StatusCode}); check API bearer authorization and MES session.");
        }
        if (!response.IsSuccessStatusCode)
            throw new MesArchiveException($"MES production count is unavailable ({(int)response.StatusCode}).");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        var rows = Parse(document.RootElement);
        var now = timeProvider.GetUtcNow();
        var synchronized = 0;
        foreach (var summary in summaries)
        {
            var processKey = ProcessKey(summary.WorkOrder, summary.ProcessType, summary.OperationCode);
            if (!groupByProcess.TryGetValue(processKey, out var groupName))
            {
                summary.MesSyncError = "The latest production result does not contain groupName.";
                continue;
            }
            if (!rows.TryGetValue(RowKey(summary.WorkOrder, groupName), out var passQty))
            {
                summary.MesSyncError = $"MES response does not contain group_NAME '{groupName}'.";
                continue;
            }
            summary.MesGroupName = groupName;
            summary.MesPassQty = passQty;
            summary.MesSyncedAt = now;
            summary.MesSyncError = null;
            synchronized++;
        }
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Synchronized MES pass_QTY for {Count} active work-order processes.", synchronized);
        return synchronized;
    }

    internal static Dictionary<string, int> Parse(JsonElement root)
    {
        var rows = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return rows;
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !TryString(item, "mo_NUMBER", out var workOrder) ||
                !TryString(item, "group_NAME", out var groupName) ||
                !TryString(item, "pass_QTY", out var passText) ||
                !int.TryParse(passText, out var passQty) || passQty < 0) continue;
            rows[RowKey(workOrder, groupName)] = passQty;
        }
        return rows;
    }

    private static bool TryString(JsonElement item, string name, out string value)
    {
        value = "";
        if (!item.TryGetProperty(name, out var property)) return false;
        value = property.ValueKind == JsonValueKind.String ? property.GetString()?.Trim() ?? "" : property.ToString();
        return value.Length > 0;
    }
    private static string RowKey(string workOrder, string groupName) => $"{workOrder.Trim()}\u001f{groupName.Trim()}";
    private static string ProcessKey(string workOrder, string processType, string operationCode) =>
        $"{workOrder.Trim()}\u001f{processType.Trim()}\u001f{operationCode.Trim()}";
}
