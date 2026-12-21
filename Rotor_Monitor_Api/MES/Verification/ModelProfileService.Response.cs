using RotorMonitor.Api.Production.Services;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class ModelProfileService
{
    public sealed record DeliveryResponse(int? Status, string Body, bool CanRetry);

    private static bool IsLineModelLock(string body)
    {
        // Some MES gateways wrap the message in JSON and escape the separator.
        try
        {
            using var json = JsonDocument.Parse(body);
            body = json.RootElement.ToString();
            if (json.RootElement.ValueKind == JsonValueKind.Object)
                body = string.Join(" ", json.RootElement.EnumerateObject().Select(field => field.Value.ToString()));
        }
        catch (JsonException) { }
        return body.Contains("LINE AND MODEL LOCKED", StringComparison.OrdinalIgnoreCase)
            && body.Contains("Rule of group accumulative failure triggered", StringComparison.OrdinalIgnoreCase);
    }

    public static string DeliveryState(DeliveryResponse reply)
    {
        if (reply.Status != null && IsLineModelLock(reply.Body)) return "WAITING_MES_UNLOCK";
        if (reply.CanRetry || IsWorkOrderFull(reply.Body) ||
            reply.Body.Contains("Target Reached (Full)", StringComparison.OrdinalIgnoreCase) ||
            reply.Body.Contains("Work Order Full", StringComparison.OrdinalIgnoreCase)) return "MES_FULL";
        if (reply.Status != null && reply.Body.Contains("MO IS NOT INLINE OR CLOSED", StringComparison.OrdinalIgnoreCase))
            return "WAITING_MES_UNLOCK";
        if (reply.Status != 200) return "UNVERIFIED";
        try
        {
            using var json = JsonDocument.Parse(reply.Body);
            if (json.RootElement.ValueKind == JsonValueKind.Object && Text(json.RootElement,"result") == "OK" &&
                Text(json.RootElement,"description") is "OK" or "N/A") return "SENT";
        }
        catch (JsonException) { }
        return "UNVERIFIED";
    }
}
