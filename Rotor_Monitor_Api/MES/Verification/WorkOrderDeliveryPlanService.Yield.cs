using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class WorkOrderDeliveryPlanService
{
    private async Task<Dictionary<string, int?>> ReadYieldAsync(ProductionResultEvent result, CancellationToken token,
        bool includeBothResults = false)
    {
        var data = JsonSerializer.SerializeToElement(await profiles.DiscoverAsync(result.WorkOrderRecord!.WorkOrderNumber,
            result.ProcessType, token, allowEmpty: true));
        var model = data.GetProperty("modelName").GetString();
        if (!string.IsNullOrWhiteSpace(model) && !string.Equals(model, result.WorkOrderRecord.Model, StringComparison.OrdinalIgnoreCase))
            throw new ModelProfileException("MES history belongs to a different model.", 409);
        var totals = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        if (data.TryGetProperty("totals", out var values))
            foreach (var entry in values.EnumerateObject())
                totals[entry.Name] = includeBothResults
                    ? checked(entry.Value.GetProperty("pass").Deserialize<int?>() + entry.Value.GetProperty("fail").Deserialize<int?>())
                    : entry.Value.GetProperty(result.Result == "FAIL" ? "fail" : "pass").Deserialize<int?>();
        var twin = RotorPartRules.Classify(result.PartName) is RotorPartKind.Front or RotorPartKind.Rear;
        return data.GetProperty("routes").EnumerateArray().Select(x => x.GetProperty("groupName").GetString()!)
            .Where(group => result.ProcessType != ProductionProcesses.ActiveBalance ||
                (twin ? RotorSequence(group) == int.MaxValue : !RotorPartRules.IsSplit(group)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(group => group, group => totals.GetValueOrDefault(group), StringComparer.OrdinalIgnoreCase);
    }
}
