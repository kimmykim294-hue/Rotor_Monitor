using System.Globalization;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.MES.Services;

public sealed class MesArchiveException(string message, int statusCode = StatusCodes.Status502BadGateway)
    : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class MesArchiveService(
    RotorMonitorDbContext db,
    IHttpClientFactory httpClientFactory,
    IMemoryCache cache,
    MesSessionStore sessionStore,
    IOptions<MesArchiveOptions> archiveOptions,
    IOptions<TimeOptions> timeOptions,
    ILogger<MesArchiveService> logger)
{
    private readonly MesArchiveOptions _options = archiveOptions.Value;
    private readonly TimeZoneInfo _plantTimeZone = ResolveTimeZone(timeOptions.Value.PlantTimeZoneId);

    public async Task<object> GetSessionStatusAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var storedSession = await sessionStore.GetForRequestAsync(context, false, cancellationToken);
        return storedSession is null
            ? new { authenticated = false, employeeId = (string?)null, plant = (string?)null, expiresAt = (DateTimeOffset?)null }
            : new { authenticated = true, storedSession.Details.EmployeeId, storedSession.Details.Plant, expiresAt = (DateTimeOffset?)storedSession.Details.ExpiresAt };
    }

    public Task LogoutAsync(HttpContext context, CancellationToken cancellationToken) =>
        sessionStore.LogoutAsync(context, cancellationToken);

    public async Task<object?> GetScopeAsync(string workOrder, CancellationToken cancellationToken)
    {
        var wo = await db.WorkOrders.AsNoTracking().SingleOrDefaultAsync(x => x.WorkOrderNumber == workOrder, cancellationToken);
        if (wo is null) return null;
        var scopes = await ReadArchiveScopesAsync(workOrder, cancellationToken);
        return new
        {
            workOrder,
            wo.Status,
            availableFrom = scopes.Count == 0 ? wo.FirstResultAt : scopes.Min(x => x.FirstResultAt),
            availableTo = scopes.Count == 0 ? wo.LastResultAt : scopes.Max(x => x.LastResultAt),
            maximumWindowMinutes = _options.MaximumWindowMinutes,
            scopes
        };
    }

    public async Task<object> SearchAsync(string workOrder, MesArchiveSearchRequest request, HttpContext context, CancellationToken cancellationToken)
    {
        var session = (await sessionStore.GetForRequestAsync(context, true, cancellationToken))!;
        if (!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization.ToString(), out var authorization) ||
            !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(authorization.Parameter))
            throw new MesArchiveException("A website login token is required for MES archive search.", StatusCodes.Status401Unauthorized);
        if (string.IsNullOrWhiteSpace(session.AccessToken) || session.AccessTokenExpiresAt <= DateTimeOffset.UtcNow)
            throw new MesArchiveException("The MES session token has expired. Please sign in again.", StatusCodes.Status401Unauthorized);

        ValidateSearch(request);
        var scopes = (await ReadArchiveScopesAsync(workOrder, cancellationToken))
            .Where(x => x.GroupName == request.GroupName && x.LineName == request.LineName).ToArray();
        if (scopes.Length == 0)
            throw new MesArchiveException("The selected group, line, or time range is outside this work order's recorded production scope.", StatusCodes.Status400BadRequest);
        var availableFrom = scopes.Min(x => x.FirstResultAt);
        var availableTo = scopes.Max(x => x.LastResultAt);
        var minuteTolerance = TimeSpan.FromMinutes(1);
        if (request.From < availableFrom.Subtract(minuteTolerance) || request.To > availableTo.Add(minuteTolerance))
            throw new MesArchiveException("The selected time range must stay inside the recorded production period.", StatusCodes.Status400BadRequest);

        var cacheKey = $"mes-results:{workOrder}:{request.GroupName}:{request.LineName}:{request.From.UtcTicks}:{request.To.UtcTicks}";
        if (!cache.TryGetValue(cacheKey, out List<MesArchiveResult>? records) || records is null)
        {
            records = await LoadFromMesAsync(workOrder, request, session, cancellationToken);
            cache.Set(cacheKey, records, TimeSpan.FromMinutes(Math.Max(1, _options.CacheMinutes)));
        }
        var filtered = string.IsNullOrWhiteSpace(request.Search) ? records : records.Where(x =>
            Contains(x.SerialNumber, request.Search) || Contains(x.WorkOrder, request.Search) ||
            Contains(x.LogId, request.Search) || Contains(x.OperatorId, request.Search)).ToList();
        var total = filtered.Count;
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)request.PageSize));
        var items = filtered.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        return new { page = request.Page, pageSize = request.PageSize, total, totalPages, source = "MES_ARCHIVE", items };
    }

    private sealed record ArchiveScope(string Id, string GroupName, string StationName, string LineName,
        string MachineId, string MachineName, DateTimeOffset FirstResultAt, DateTimeOffset LastResultAt,
        long ResultCount, string TimeSource);

    private async Task<List<ArchiveScope>> ReadArchiveScopesAsync(string workOrder, CancellationToken token)
    {
        // New results carry the confirmed destination on the delivery record.
        var delivered = await db.Database.SqlQuery<ArchiveScope>($"""
            WITH sent AS (
                SELECT result_id,min(changed_at) AS sent_at
                FROM mes_delivery_history
                WHERE state=mes_delivery_state_code('SENT')
                GROUP BY result_id
            )
            SELECT jsonb_build_array(min(d.result_id), route.value->>'Group',
                COALESCE(route.value->>'Station',''), route.value->>'Line')::text AS "Id",
                route.value->>'Group' AS "GroupName", COALESCE(route.value->>'Station','') AS "StationName",
                route.value->>'Line' AS "LineName", m."MachineId", m."MachineName",
                min(sent.sent_at) AS "FirstResultAt", max(sent.sent_at) AS "LastResultAt",
                count(DISTINCT d.result_id) AS "ResultCount",'MES_SENT'::text AS "TimeSource"
            FROM mes_delivery d
            JOIN sent ON sent.result_id=d.result_id
            JOIN production_result_events e ON e."Id"=d.result_id
            JOIN machines m ON m."Id"=e."MachineRefId"
            CROSS JOIN LATERAL jsonb_array_elements(
                CASE jsonb_typeof(d.destination)
                    WHEN 'array' THEN d.destination
                    WHEN 'object' THEN jsonb_build_array(d.destination)
                    ELSE '[]'::jsonb END) route
            WHERE d.wo={workOrder} AND d.state=mes_delivery_state_code('SENT') AND d.destination IS NOT NULL
                AND NULLIF(route.value->>'Group','') IS NOT NULL AND NULLIF(route.value->>'Line','') IS NOT NULL
            GROUP BY route.value->>'Group', COALESCE(route.value->>'Station',''), route.value->>'Line',
                m."MachineId", m."MachineName"
            """).ToListAsync(token);
        // Older machines supplied Group/Station themselves. Keep those windows searchable.
        var historical = await db.WorkOrderProductionScopes.AsNoTracking()
            .Where(x => x.WorkOrderRecord.WorkOrderNumber == workOrder && x.GroupName != "" && x.LineName != "")
            .Select(x => new ArchiveScope(x.Id.ToString(), x.GroupName, x.StationName, x.LineName,
                x.Machine.MachineId, x.Machine.MachineName, x.FirstResultAt, x.LastResultAt, x.ResultCount,
                "PRODUCTION_FALLBACK"))
            .ToListAsync(token);
        var scopes = delivered.Count > 0 ? delivered : historical;
        return scopes.OrderBy(x => x.FirstResultAt).ThenBy(x => x.Id).ToList();
    }

    private async Task<List<MesArchiveResult>> LoadFromMesAsync(string workOrder, MesArchiveSearchRequest request,
        StoredMesSession storedSession, CancellationToken cancellationToken)
    {
        var session = storedSession.LoginResponse;
        var payload = new
        {
            moList = new[] { workOrder },
            finalFlag = false,
            from = FormatMesTime(request.From),
            to = FormatMesTime(request.To),
            session
        };
        using var response = await PostAsync("MesData", "mes/get-test-data", payload, cancellationToken,
            storedSession.AccessToken, workOrder, storedSession.Details.Id);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            await sessionStore.RevokeAsync(storedSession, cancellationToken);
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
            logger.LogWarning(
                "MES archive rejected session for employee {EmployeeId}, plant {Plant}, status {StatusCode}: {ResponseBody}",
                session.TryGetProperty("employeeId", out var employeeId) ? employeeId.GetString() : null,
                session.TryGetProperty("plant", out var plant) ? plant.GetString() : null,
                (int)response.StatusCode,
                responseBody);
            throw new MesArchiveException(
                GetMesSessionError(responseBody, response.StatusCode),
                StatusCodes.Status401Unauthorized);
        }
        if (!response.IsSuccessStatusCode)
            throw new MesArchiveException($"MES archive is unavailable ({(int)response.StatusCode}).");
        var envelope = await response.Content.ReadFromJsonAsync<MesTestDataEnvelope>(cancellationToken: cancellationToken)
            ?? throw new MesArchiveException("MES returned an invalid archive response.");
        if (!envelope.Success) throw new MesArchiveException(envelope.Message ?? "MES archive search failed.");
        // The MES endpoint's lineList/groupList query path can stall even though the
        // equivalent work-order/time request returns immediately. Rotor's production
        // group is also a process label (for example BALANCING), while MES can return
        // a different group key (for example ROTOR_BALANCE), so it must not be used
        // as an MES data filter. Match the proven request and scope the rows by line.
        var scopedRows = envelope.Data.Where(row =>
            EqualsMesValue(row.LineName, request.LineName)).ToList();
        if (scopedRows.Count > _options.MaximumRecords)
            throw new MesArchiveException($"MES returned more than {_options.MaximumRecords:N0} records. Please select a shorter time range.", StatusCodes.Status413PayloadTooLarge);

        var records = scopedRows.Select(MapResult)
            .GroupBy(x => string.IsNullOrWhiteSpace(x.LogId)
                ? $"{x.SerialNumber}|{x.TestAt:O}|{x.Result}" : x.LogId, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.First()).OrderByDescending(x => x.TestAt).ToList();
        logger.LogInformation("MES archive search completed for WO {WorkOrder}, group {Group}, line {Line}, records {Count}",
            workOrder, request.GroupName, request.LineName, records.Count);
        return records;
    }

    private MesArchiveResult MapResult(MesTestDataRow row) => new(
        row.LogId, row.SerialNumber, row.WorkOrder, row.ModelName, row.ModelDescription,
        row.Result?.Trim().ToUpperInvariant(), ParseMesTime(row.TestDate), row.EmployeeNumber,
        row.GroupName, row.StationName, row.LineName, row.EquipmentId, row.SubProgram,
        row.SubProgramVersion, row.TestItemFilePath, row.LogDataFilePath, row.TestData);

    private async Task<HttpResponseMessage> PostAsync(string clientName, string path, object payload,
        CancellationToken cancellationToken, string? bearerToken = null, string? workOrder = null,
        string? sessionId = null)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(payload)
            };
            if (!string.IsNullOrWhiteSpace(bearerToken))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            logger.LogInformation(
                "Sending MES archive request for WO {WorkOrder}; path={Path}, sessionId={SessionId}, hasBearer={HasBearer}",
                workOrder, path, sessionId, !string.IsNullOrWhiteSpace(bearerToken));
            var response = await httpClientFactory.CreateClient(clientName).SendAsync(request, cancellationToken);
            logger.LogInformation(
                "MES archive responded for WO {WorkOrder}; status={StatusCode}, elapsedMs={ElapsedMilliseconds}",
                workOrder, (int)response.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return response;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "MES archive timed out for WO {WorkOrder}; path={Path}, sessionId={SessionId}, hasBearer={HasBearer}, elapsedMs={ElapsedMilliseconds}",
                workOrder, path, sessionId, !string.IsNullOrWhiteSpace(bearerToken),
                Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw new MesArchiveException("MES did not respond within the allowed time.", StatusCodes.Status504GatewayTimeout);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "MES connection failed for {Path}", path);
            throw new MesArchiveException("MES cannot be reached at this time.");
        }
    }

    private void ValidateSearch(MesArchiveSearchRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.GroupName) || string.IsNullOrWhiteSpace(request.LineName))
            throw new MesArchiveException("Group and line are required.", StatusCodes.Status400BadRequest);
        if (request.From > request.To)
            throw new MesArchiveException("From must not be later than To.", StatusCodes.Status400BadRequest);
        if (request.To - request.From > TimeSpan.FromMinutes(_options.MaximumWindowMinutes))
            throw new MesArchiveException($"A search window cannot exceed {_options.MaximumWindowMinutes} minutes.", StatusCodes.Status400BadRequest);
        if (request.Page < 1 || request.PageSize is < 1 or > 100)
            throw new MesArchiveException("Page must be at least 1 and pageSize must be between 1 and 100.", StatusCodes.Status400BadRequest);
    }

    private string FormatMesTime(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, _plantTimeZone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private DateTimeOffset? ParseMesTime(string? value)
    {
        if (!DateTime.TryParseExact(value, "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local)) return null;
        var offset = _plantTimeZone.GetUtcOffset(local);
        return new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), offset);
    }

    private static bool Contains(string? value, string search) => value?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true;
    private static bool EqualsMesValue(string? value, string expected) =>
        string.Equals(value?.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);
    private static string GetMesSessionError(string responseBody, HttpStatusCode statusCode)
    {
        if (!string.IsNullOrWhiteSpace(responseBody))
        {
            try
            {
                using var document = JsonDocument.Parse(responseBody);
                var root = document.RootElement;
                foreach (var propertyName in new[] { "message", "title", "error", "detail" })
                    if (root.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(value.GetString()))
                        return $"MES rejected the session: {value.GetString()}";
            }
            catch (JsonException)
            {
                // The upstream response was not JSON. Keep the public error generic.
            }
        }

        return $"MES rejected the session ({(int)statusCode}). Please sign in again.";
    }
    private static TimeZoneInfo ResolveTimeZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time"); }
    }
}

public sealed record StoredMesSession(MesSession Details, JsonElement LoginResponse,
    string? AccessToken = null, DateTimeOffset? AccessTokenExpiresAt = null);

public sealed record MesArchiveResult(
    string? LogId, string? SerialNumber, string? WorkOrder, string? Model,
    string? ModelDescription, string? Result, DateTimeOffset? TestAt, string? OperatorId,
    string? GroupName, string? StationName, string? LineName, string? EquipmentId,
    string? SubProgram, string? SubProgramVersion, string? TestItemFilePath,
    string? LogDataFilePath, JsonElement? TestData);
