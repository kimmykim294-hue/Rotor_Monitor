using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Services;

public sealed class MesArchiveException(string message, int statusCode = StatusCodes.Status502BadGateway)
    : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed class MesArchiveService(
    RotorMonitorDbContext db,
    IHttpClientFactory httpClientFactory,
    IMemoryCache cache,
    IOptions<MesArchiveOptions> archiveOptions,
    IOptions<TimeOptions> timeOptions,
    TimeProvider timeProvider,
    ILogger<MesArchiveService> logger)
{
    public const string SessionCookie = "rotor_mes_session";
    private readonly MesArchiveOptions _options = archiveOptions.Value;
    private readonly TimeZoneInfo _plantTimeZone = ResolveTimeZone(timeOptions.Value.PlantTimeZoneId);

    public async Task<object> LoginAsync(MesLoginRequest request, HttpContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
            throw new MesArchiveException("Username and password are required.", StatusCodes.Status400BadRequest);

        using var response = await PostAsync("MesAuthentication", "auth/mes-login",
            new { username = request.Username.Trim(), password = request.Password }, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new MesArchiveException("MES username or password is incorrect.", StatusCodes.Status401Unauthorized);
        if (!response.IsSuccessStatusCode)
            throw new MesArchiveException($"MES login is unavailable ({(int)response.StatusCode}).");

        var loginResponse = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
        if (loginResponse.ValueKind != JsonValueKind.Object) throw new MesArchiveException("MES returned an invalid session.");
        var sessionJson = loginResponse.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            ? data
            : loginResponse;
        var session = sessionJson.Deserialize<MesSession>()
            ?? throw new MesArchiveException("MES returned an invalid session.");
        if (!session.IsActive || string.IsNullOrWhiteSpace(session.Token) || session.ExpiresAt <= timeProvider.GetUtcNow())
            throw new MesArchiveException("MES returned an inactive or expired session.", StatusCodes.Status401Unauthorized);

        var sessionKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        // The MES data API expects the MesLoginResponse itself, not an optional
        // outer "data" wrapper returned by the authentication API.
        var storedSession = new StoredMesSession(session, sessionJson.Clone());
        cache.Set(SessionKey(sessionKey), storedSession, session.ExpiresAt);
        context.Response.Cookies.Append(SessionCookie, sessionKey, new CookieOptions
        {
            HttpOnly = true,
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Expires = session.ExpiresAt,
            IsEssential = true,
            Path = "/"
        });
        return new { authenticated = true, session.EmployeeId, session.Plant, session.ExpiresAt };
    }

    public object GetSessionStatus(HttpContext context)
    {
        var storedSession = GetSession(context, false);
        return storedSession is null
            ? new { authenticated = false, employeeId = (string?)null, plant = (string?)null, expiresAt = (DateTimeOffset?)null }
            : new { authenticated = true, storedSession.Details.EmployeeId, storedSession.Details.Plant, expiresAt = (DateTimeOffset?)storedSession.Details.ExpiresAt };
    }

    public void Logout(HttpContext context)
    {
        if (context.Request.Cookies.TryGetValue(SessionCookie, out var key)) cache.Remove(SessionKey(key));
        context.Response.Cookies.Delete(SessionCookie, new CookieOptions { Path = "/" });
    }

    public async Task<object?> GetScopeAsync(string workOrder, CancellationToken cancellationToken)
    {
        var wo = await db.WorkOrders.AsNoTracking().SingleOrDefaultAsync(x => x.WorkOrderNumber == workOrder, cancellationToken);
        if (wo is null) return null;
        var scopes = await db.WorkOrderProductionScopes.AsNoTracking()
            .Where(x => x.WorkOrder == workOrder)
            .OrderBy(x => x.FirstResultAt)
            .Select(x => new
            {
                x.Id,
                x.GroupName,
                x.StationName,
                x.LineName,
                x.MachineId,
                x.FirstResultAt,
                x.LastResultAt,
                x.ResultCount
            }).ToListAsync(cancellationToken);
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
        var session = GetSession(context, true)!;
        if (!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization.ToString(), out var authorization) ||
            !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(authorization.Parameter))
            throw new MesArchiveException("A website login token is required for MES archive search.", StatusCodes.Status401Unauthorized);

        ValidateSearch(request);
        var scopes = await db.WorkOrderProductionScopes.AsNoTracking().Where(x =>
            x.WorkOrder == workOrder && x.GroupName == request.GroupName && x.LineName == request.LineName)
            .ToListAsync(cancellationToken);
        if (scopes.Count == 0)
            throw new MesArchiveException("The selected group, line, or time range is outside this work order's recorded production scope.", StatusCodes.Status400BadRequest);
        var availableFrom = scopes.Min(x => x.FirstResultAt);
        var availableTo = scopes.Max(x => x.LastResultAt);
        var minuteTolerance = TimeSpan.FromMinutes(1);
        if (request.From < availableFrom.Subtract(minuteTolerance) || request.To > availableTo.Add(minuteTolerance))
            throw new MesArchiveException("The selected time range must stay inside the recorded production period.", StatusCodes.Status400BadRequest);

        var cacheKey = $"mes-results:{workOrder}:{request.GroupName}:{request.LineName}:{request.From.UtcTicks}:{request.To.UtcTicks}";
        if (!cache.TryGetValue(cacheKey, out List<MesArchiveResult>? records) || records is null)
        {
            records = await LoadFromMesAsync(workOrder, request, session, authorization.Parameter, cancellationToken);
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

    private async Task<List<MesArchiveResult>> LoadFromMesAsync(string workOrder, MesArchiveSearchRequest request,
        StoredMesSession storedSession, string websiteToken, CancellationToken cancellationToken)
    {
        var session = storedSession.LoginResponse;
        var payload = new
        {
            moList = new[] { workOrder },
            lineList = new[] { request.LineName },
            groupList = new[] { request.GroupName },
            finalFlag = false,
            from = FormatMesTime(request.From),
            to = FormatMesTime(request.To),
            session
        };
        using var response = await PostAsync("MesData", "mes/get-test-data", payload, cancellationToken, websiteToken);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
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
        if (envelope.Data.Count > _options.MaximumRecords)
            throw new MesArchiveException($"MES returned more than {_options.MaximumRecords:N0} records. Please select a shorter time range.", StatusCodes.Status413PayloadTooLarge);

        var records = envelope.Data.Select(MapResult)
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
        CancellationToken cancellationToken, string? bearerToken = null)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(payload)
            };
            if (!string.IsNullOrWhiteSpace(bearerToken))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            return await httpClientFactory.CreateClient(clientName).SendAsync(request, cancellationToken);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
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

    private StoredMesSession? GetSession(HttpContext context, bool required)
    {
        StoredMesSession? session = null;
        if (context.Request.Cookies.TryGetValue(SessionCookie, out var key)) cache.TryGetValue(SessionKey(key), out session);
        if (session is not null && (!session.Details.IsActive || session.Details.ExpiresAt <= timeProvider.GetUtcNow())) session = null;
        if (required && session is null) throw new MesArchiveException("MES_SESSION_REQUIRED", StatusCodes.Status401Unauthorized);
        return session;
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

    private static string SessionKey(string key) => $"mes-session:{key}";
    private static bool Contains(string? value, string search) => value?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true;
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

internal sealed record StoredMesSession(MesSession Details, JsonElement LoginResponse);

public sealed record MesArchiveResult(
    string? LogId, string? SerialNumber, string? WorkOrder, string? Model,
    string? ModelDescription, string? Result, DateTimeOffset? TestAt, string? OperatorId,
    string? GroupName, string? StationName, string? LineName, string? EquipmentId,
    string? SubProgram, string? SubProgramVersion, string? TestItemFilePath,
    string? LogDataFilePath, JsonElement? TestData);
