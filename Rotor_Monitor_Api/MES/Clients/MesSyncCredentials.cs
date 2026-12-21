using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace RotorMonitor.Api.MES.Services;

internal sealed record MesSyncCredentials(string AccessToken, DateTimeOffset ExpiresAt)
{
    // The response comes directly from AuthApi, never from a client-supplied token.
    internal static MesSyncCredentials FromLoginResponse(string body, DateTimeOffset now)
    {
        using var document = JsonDocument.Parse(body);
        var token = FindToken(document.RootElement);
        return FromAccessToken(token, now);
    }

    internal static MesSyncCredentials FromAccessToken(string? token, DateTimeOffset now)
    {
        var handler = new JwtSecurityTokenHandler();
        if (string.IsNullOrWhiteSpace(token) || !handler.CanReadToken(token))
            throw new MesArchiveException("Authentication returned no usable access token.");
        var jwt = handler.ReadJwtToken(token);
        var expires = new DateTimeOffset(jwt.ValidTo, TimeSpan.Zero);
        if (expires <= now)
            throw new MesArchiveException("Authentication returned an expired access token.");
        return new(token, expires);
    }

    private static string? FindToken(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in new[] { "token", "accessToken", "access_token", "jwtToken" })
            if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString())) return value.GetString();
        foreach (var property in element.EnumerateObject())
            if (FindToken(property.Value) is { } nested) return nested;
        return null;
    }

    internal HttpRequestMessage CreateRequest(string[] workOrders, JsonElement session)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "mes/get-mo-pass-yield")
        {
            Content = JsonContent.Create(new { moList = workOrders, session })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
        return request;
    }
}
