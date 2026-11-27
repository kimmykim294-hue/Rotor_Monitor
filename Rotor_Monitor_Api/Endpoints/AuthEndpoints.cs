using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using RotorMonitor.Api.Services;

namespace RotorMonitor.Api.Endpoints;

public static class AuthEndpoints
{
    public sealed record LoginRequest(string Username, string Password);

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/auth/login", async (LoginRequest credentials,
            IHttpClientFactory clients,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(credentials.Username) || string.IsNullOrWhiteSpace(credentials.Password))
                return Results.BadRequest(new { message = "Username and password are required." });
            try
            {
                using var response = await clients.CreateClient("AuthApi").PostAsJsonAsync(
                    "auth/login", new { username = credentials.Username.Trim(), password = credentials.Password },
                    cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!response.IsSuccessStatusCode)
                    return Results.Content(body, response.Content.Headers.ContentType?.ToString() ?? "application/json",
                        statusCode: (int)response.StatusCode);
                return Results.Content(body, response.Content.Headers.ContentType?.ToString() ?? "application/json",
                    statusCode: (int)response.StatusCode);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Results.Problem("Authentication service timed out.", statusCode: 504);
            }
            catch (HttpRequestException)
            {
                return Results.Problem("Unable to connect to the authentication service.", statusCode: 502);
            }
        }).AllowAnonymous().WithTags("Authentication");

        endpoints.MapPost("/auth/mes-session", async (LoginRequest credentials,
            MesSessionStore mesSessions, MesProductionSyncTrigger mesSync,
            HttpContext context, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(credentials.Username) || string.IsNullOrWhiteSpace(credentials.Password))
                return Results.BadRequest(new { message = "Username and password are required." });
            if (!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var authorization) ||
                !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
                return Results.Unauthorized();
            try
            {
                var syncCredentials = MesSyncCredentials.FromAccessToken(
                    authorization.Parameter, TimeProvider.System.GetUtcNow());
                await mesSessions.LoginAsync(credentials.Username, credentials.Password, context, cancellationToken,
                    syncCredentials.AccessToken, syncCredentials.ExpiresAt);
                mesSync.Request();
                return Results.NoContent();
            }
            catch (MesArchiveException exception)
            {
                return Results.Problem(exception.Message, statusCode: exception.StatusCode);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Results.Problem("MES authentication service timed out.", statusCode: 504);
            }
            catch (HttpRequestException)
            {
                return Results.Problem("Unable to connect to the MES authentication service.", statusCode: 502);
            }
        }).WithTags("Authentication");

        endpoints.MapGet("/auth/me", (ClaimsPrincipal user) => Results.Ok(new
        {
            username = RotorMonitor.Api.Extensions.UserIdentity.Actor(user),
            canEditMachineLocation = RotorMonitor.Api.Extensions.PermissionClaims.HasPermission(user,
                RotorMonitor.Api.Extensions.PermissionCatalog.EditMachineLocation),
            roles = RotorMonitor.Api.Extensions.AdminAccess.GetRoles(user),
            permissions = RotorMonitor.Api.Extensions.PermissionClaims.GetPermissions(user)
        })).WithTags("Authentication");
        endpoints.MapGet("/auth/profile-photo", GetProfilePhotoAsync).WithTags("Authentication");
        return endpoints;
    }

    private static async Task<IResult> GetProfilePhotoAsync(ClaimsPrincipal user, HttpContext context,
        IHttpClientFactory clients, CancellationToken cancellationToken)
    {
        var employeeCode = new[] { "employeeCode", "employeeId", "empNo", "emp_no", "sub" }
            .Select(type => user.FindFirst(type)?.Value).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        if (string.IsNullOrWhiteSpace(employeeCode)) return Results.Ok(new { thumbnailPhoto = "" });
        if (!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var authorization))
            return Results.Unauthorized();

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"users/{Uri.EscapeDataString(employeeCode)}");
            request.Headers.Authorization = authorization;
            using var response = await clients.CreateClient("AccountProfileApi").SendAsync(request,
                cancellationToken);
            if (!response.IsSuccessStatusCode) return Results.Ok(new { thumbnailPhoto = "" });
            using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
            return Results.Ok(new { thumbnailPhoto = FindPhoto(document.RootElement) });
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            return Results.Ok(new { thumbnailPhoto = "" });
        }
    }

    private static string FindPhoto(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (new[] { "thumbnailPhoto", "photo", "avatar", "profileImage" }
                        .Contains(property.Name, StringComparer.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String)
                    return property.Value.GetString()?.Trim() ?? "";
                var nested = FindPhoto(property.Value);
                if (nested.Length > 0) return nested;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray())
            {
                var nested = FindPhoto(item);
                if (nested.Length > 0) return nested;
            }
        return "";
    }
}
