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
    public async Task<object> DiscoverAsync(string workOrder, string? processType, CancellationToken token, bool allowEmpty = false)
    {
        workOrder = workOrder.Trim();
        if (workOrder.Length == 0) throw new ModelProfileException("Work order is required.", 400);
        var session = await sessions.GetLatestActiveAsync(token)
            ?? throw new ModelProfileException("MES login is required before discovering a profile.", 409);
        using var request = new HttpRequestMessage(HttpMethod.Post, "mes/get-mo-pass-yield")
        {
            Content = JsonContent.Create(new { moList = new[] { workOrder }, session = session.LoginResponse })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        JsonDocument document;
        try
        {
            using var response = await clients.CreateClient("MesData").SendAsync(request, token);
            if (!response.IsSuccessStatusCode)
                throw new ModelProfileException($"MES discovery failed (HTTP {(int)response.StatusCode}).", 502);
            document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
        }
        catch (ModelProfileException) { throw; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new ModelProfileException("MES discovery timed out.", 504); }
        catch (HttpRequestException)
        { throw new ModelProfileException("Cannot connect to MES discovery service.", 502); }
        catch (JsonException)
        { throw new ModelProfileException("MES returned invalid discovery data.", 502); }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ModelProfileException("MES history response must be an object.", 502);
            if (root.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.False)
                throw new ModelProfileException("MES history query was unsuccessful. Verification will be retried without resending.", 502);
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new ModelProfileException("MES returned no route history for this work order.", 404);
            var rows = data.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object &&
                (Text(x, "mo_NUMBER").Length == 0 || string.Equals(Text(x, "mo_NUMBER"), workOrder, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (allowEmpty && data.GetArrayLength() == 0)
                return new { modelName = "", routes = Array.Empty<object>() };
            var models = rows.Select(x => Text(x, "model_NAME")).Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (models.Length == 0) throw new ModelProfileException("MES history does not contain a model name.", 422);
            if (models.Length > 1) throw new ModelProfileException("MES history contains more than one model for this work order.", 409);
            var catalog = await db.MesGroupCatalog.AsNoTracking().ToDictionaryAsync(x => x.GroupName, StringComparer.OrdinalIgnoreCase, token);
            var requestedProcess = string.IsNullOrWhiteSpace(processType) ? null : ProductionProcesses.Normalize(processType);
            var allRoutes = rows.Select(x => new
                {
                    groupName = Text(x, "group_NAME"), routeCode = NullText(x, "route_CODE"),
                    routeName = NullText(x, "route_NAME"), stepSequence = Int(x, "step_SEQUENCE"),
                    recognized = catalog.TryGetValue(Text(x, "group_NAME"), out var mapping) && mapping.Status == "ACTIVE" &&
                        (requestedProcess is null || mapping.ProcessType == requestedProcess),
                    mappingStatus = catalog.TryGetValue(Text(x, "group_NAME"), out var current) ? current.Status : "UNMAPPED",
                    mappedProcessType = catalog.TryGetValue(Text(x, "group_NAME"), out var mapped) ? mapped.ProcessType : null
                })
                .Where(x => x.groupName.Length > 0)
                .DistinctBy(x => $"{x.groupName}\u001f{x.routeCode}", StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x.stepSequence).ThenBy(x => x.groupName).ToArray();
            var routes = allRoutes.Where(x => x.recognized).ToArray();
            var totals = rows.GroupBy(x => Text(x, "group_NAME"), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => new { pass = g.Max(x => Int(x, "pass_QTY")), fail = g.Max(x => Int(x, "fail_QTY")) }, StringComparer.OrdinalIgnoreCase);
            return new
            {
                workOrder, modelName = models[0],
                modelDescription = rows.Select(x => NullText(x, "model_DESC")).FirstOrDefault(x => x is not null),
                processType = requestedProcess, routes, allRoutes, totals,
                warning = routes.Length == 0 ? "No configured MES group was found for this Work Order. Review the returned routes and map the correct group." : null
            };
        }
    }
}
