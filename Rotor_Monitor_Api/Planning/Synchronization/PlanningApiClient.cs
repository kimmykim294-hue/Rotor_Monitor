using RotorMonitor.Api.MES.Services;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Planning.Services;

using RotorMonitor.Api.Domain;

public sealed record PlanningScheduleSource(
    long SourceScheduleId, string ScheduleNo, string WorkOrderNumber, string Model,
    int TargetQty, string LineCode, string? RouteCode, DateTimeOffset DpsStartDate,
    DateTimeOffset? MesStartDate, DateTimeOffset SourceUpdatedAt, ScheduleFlag Flag);

public sealed class PlanningApiException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class PlanningApiClient(HttpClient client, IOptions<PlanningOptions> options,
    ILogger<PlanningApiClient> logger)
{
    private readonly PlanningOptions _options = options.Value;

    public async Task<PlanningScheduleSource[]> GetByWorkOrderAsync(
        string workOrder, string accessToken, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workOrder);
        var uri = "schedules?" + string.Join('&', new Dictionary<string, string>
        {
            ["moNumber"] = workOrder.Trim(),
            ["sort"] = "dpS_StartDate",
            ["sortDirection"] = "asc",
            ["page"] = "1",
            ["pageSize"] = "100"
        }.Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value)}"));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            throw new MesArchiveException("Planning API rejected the current login token.", StatusCodes.Status401Unauthorized);
        if (!response.IsSuccessStatusCode)
            throw new PlanningApiException($"Planning schedule API returned HTTP {(int)response.StatusCode}.");
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new PlanningApiException("Planning response has no data array.");
        var results = new List<PlanningScheduleSource>();
        foreach (var row in data.EnumerateArray())
        {
            var line = row.ValueKind == JsonValueKind.Object && row.TryGetProperty("lineCode", out var lineValue) &&
                lineValue.ValueKind == JsonValueKind.String ? lineValue.GetString()?.Trim() ?? "" : "";
            if (!IsManagedLine(line)) continue;
            try
            {
                var parsed = Parse(row);
                if (string.Equals(parsed.WorkOrderNumber, workOrder.Trim(), StringComparison.OrdinalIgnoreCase))
                    results.Add(parsed);
            }
            catch (PlanningApiException exception)
            {
                logger.LogInformation("Planning WO search skipped an invalid schedule: {Reason}", exception.Message);
            }
        }
        return results.OrderBy(x => x.DpsStartDate).ThenBy(x => x.SourceScheduleId).ToArray();
    }

    public async Task<PlanningScheduleSource[]> GetSchedulesAsync(
        DateTimeOffset from, DateTimeOffset to, string accessToken, CancellationToken token,
        Func<CancellationToken, Task>? heartbeat = null)
    {
        var values = new Dictionary<long, PlanningScheduleSource>();
        var invalidRows = 0;
        var invalidSamples = new List<string>(3);
        for (var page = 1; page <= _options.MaximumPagesPerRun; page++)
        {
            if (heartbeat != null) await heartbeat(token);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(_options.RequestTimeoutSeconds));
            var uri = "schedules?" + string.Join('&', new Dictionary<string, string>
            {
                ["fromDate"] = from.UtcDateTime.ToString("O"),
                ["toDate"] = to.UtcDateTime.ToString("O"),
                // DPS start is the planned production date. MES target/start dates
                // describe MES execution and must not drive the planning sequence.
                ["sort"] = "dpS_StartDate",
                ["sortDirection"] = "asc",
                ["page"] = page.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["pageSize"] = _options.PageSize.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }.Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value)}"));
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            HttpResponseMessage response;
            try { response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token); }
            catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException && !token.IsCancellationRequested)
            { throw new PlanningApiException("Planning schedule API is unavailable.", exception); }
            using (response)
            {
                if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
                    throw new MesArchiveException("Planning API rejected the current login token.", StatusCodes.Status401Unauthorized);
                if (!response.IsSuccessStatusCode)
                    throw new PlanningApiException($"Planning schedule API returned HTTP {(int)response.StatusCode}.");
                JsonDocument document;
                try { document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(deadline.Token), cancellationToken: deadline.Token); }
                catch (JsonException exception) { throw new PlanningApiException("Planning schedule API returned invalid JSON.", exception); }
                using (document)
                {
                    var root = document.RootElement;
                    if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                        throw new PlanningApiException("Planning response has no data array.");
                    foreach (var row in data.EnumerateArray())
                    {
                        var line = row.ValueKind == JsonValueKind.Object && row.TryGetProperty("lineCode", out var lineValue) &&
                            lineValue.ValueKind == JsonValueKind.String ? lineValue.GetString()?.Trim() ?? "" : "";
                        if (!IsManagedLine(line)) continue;
                        PlanningScheduleSource parsed;
                        try { parsed = Parse(row); }
                        catch (PlanningApiException exception)
                        {
                            invalidRows++;
                            if (invalidSamples.Count < 3) invalidSamples.Add(exception.Message);
                            continue;
                        }
                        if (values.TryGetValue(parsed.SourceScheduleId, out var old) && old.SourceUpdatedAt >= parsed.SourceUpdatedAt) continue;
                        values[parsed.SourceScheduleId] = parsed;
                        if (values.Count > _options.MaximumSchedulesPerRun)
                            throw new PlanningApiException($"Planning response exceeded {_options.MaximumSchedulesPerRun:N0} schedules.");
                    }
                    var hasNext = root.TryGetProperty("pagination", out var pagination) &&
                        pagination.ValueKind == JsonValueKind.Object &&
                        pagination.TryGetProperty("hasNextPage", out var next) && next.ValueKind == JsonValueKind.True;
                    if (!hasNext)
                    {
                        if (invalidRows > 0)
                            logger.LogWarning("Planning sync skipped {InvalidRows} invalid rows. Samples: {Samples}",
                                invalidRows, string.Join(" | ", invalidSamples));
                        return values.Values.OrderBy(x => x.DpsStartDate).ThenBy(x => x.SourceScheduleId).ToArray();
                    }
                }
            }
        }
        throw new PlanningApiException($"Planning response exceeded {_options.MaximumPagesPerRun:N0} pages.");
    }

    private static PlanningScheduleSource Parse(JsonElement row)
    {
        static string Text(JsonElement value, string name) =>
            value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
                ? property.GetString()?.Trim() ?? "" : "";
        static DateTimeOffset? Date(JsonElement value, string name) =>
            value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String &&
            property.TryGetDateTimeOffset(out var date) ? date : null;
        if (!row.TryGetProperty("id", out var idValue) || !idValue.TryGetInt64(out var id) || id <= 0)
            throw new PlanningApiException("Planning schedule contains an invalid id.");
        var wo = Text(row, "moNumber");
        var model = Text(row, "model");
        // DPS start is the planned production date used for schedule ordering.
        // MES start is the actual start reported after production begins.
        var targetAt = Date(row, "dpS_StartDate");
        var updatedAt = Date(row, "updateDate") ?? Date(row, "createDate");
        if (wo.Length == 0 || model.Length == 0 || targetAt is null || updatedAt is null)
            throw new PlanningApiException($"Planning schedule {id} is missing moNumber, model, dpS_StartDate or updateDate.");
        var routeCode = Text(row, "routeCode");
        return new(id, Text(row, "scheduleNo"), wo, model, 0, Text(row, "lineCode"),
            routeCode.Length == 0 ? null : routeCode,
            targetAt.Value, Date(row, "meS_StartDate"), updatedAt.Value, ParseFlag(Text(row, "flag")));
    }

    internal static ScheduleFlag ParseFlag(string value)
    {
        var flag = string.Concat(value.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        return flag switch
        {
            "PAUSE" or "\u66AB\u505C\u4E2D--PAUSE" or "\u6682\u505C\u4E2D--PAUSE" => ScheduleFlag.Paused,
            "CLOSE" => ScheduleFlag.Closed,
            "UNPRODUCED" or "\u672A\u751F\u7522--UNPRODUCED" => ScheduleFlag.Unproduced,
            "INPRODUCTION" or "\u751F\u7522\u4E2D--INPRODUCTION" => ScheduleFlag.InProduction,
            _ => ScheduleFlag.Unknown
        };
    }

    internal static bool IsManagedLine(string? lineCode) =>
        !string.IsNullOrWhiteSpace(lineCode) && (lineCode.StartsWith("AHF", StringComparison.OrdinalIgnoreCase) ||
        lineCode.StartsWith("STF", StringComparison.OrdinalIgnoreCase) ||
        lineCode.StartsWith("AMF", StringComparison.OrdinalIgnoreCase));
}
