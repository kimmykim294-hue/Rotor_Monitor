using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed class MesSessionStore(
    RotorMonitorDbContext db,
    IHttpClientFactory clients,
    IDataProtectionProvider protectionProvider,
    TimeProvider timeProvider)
{
    public const string CookieName = "rotor_mes_session";
    private readonly IDataProtector _protector = protectionProvider.CreateProtector("RotorMonitor.MesSession.v1");

    public async Task<StoredMesSession> LoginAsync(string username, string password, HttpContext context,
        CancellationToken cancellationToken, string accessToken, DateTimeOffset accessTokenExpiresAt)
    {
        using var response = await clients.CreateClient("MesAuthentication").PostAsJsonAsync("auth/mes-login",
            new { username = username.Trim(), password }, cancellationToken);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new MesArchiveException("MES username or password is incorrect.", StatusCodes.Status401Unauthorized);
        if (!response.IsSuccessStatusCode)
            throw new MesArchiveException($"MES login is unavailable ({(int)response.StatusCode}).");

        var root = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
        var sessionJson = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) &&
                          data.ValueKind == JsonValueKind.Object ? data : root;
        var details = sessionJson.Deserialize<MesSession>()
            ?? throw new MesArchiveException("MES returned an invalid session.");
        if (!details.IsActive || string.IsNullOrWhiteSpace(details.Token) || details.ExpiresAt <= timeProvider.GetUtcNow())
            throw new MesArchiveException("MES returned an inactive or expired session.", StatusCodes.Status401Unauthorized);

        var rawKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var now = timeProvider.GetUtcNow();
        db.MesSessionLeases.Add(new MesSessionLease
        {
            SessionKeyHash = Hash(rawKey),
            ProtectedSession = _protector.Protect(JsonSerializer.Serialize(new
            {
                session = sessionJson, accessToken, accessTokenExpiresAt
            })),
            EmployeeId = details.EmployeeId,
            Plant = details.Plant,
            ExpiresAt = details.ExpiresAt,
            CreatedAt = now,
            LastUsedAt = now
        });
        await db.SaveChangesAsync(cancellationToken);
        context.Response.Cookies.Append(CookieName, rawKey, CookieOptions(context, details.ExpiresAt));
        return new StoredMesSession(details, sessionJson.Clone(), accessToken, accessTokenExpiresAt);
    }

    public async Task<StoredMesSession?> GetForRequestAsync(HttpContext context, bool required,
        CancellationToken cancellationToken)
    {
        StoredMesSession? session = null;
        if (context.Request.Cookies.TryGetValue(CookieName, out var key))
        {
            var lease = await db.MesSessionLeases.AsNoTracking().SingleOrDefaultAsync(x => x.SessionKeyHash == Hash(key), cancellationToken);
            session = ReadActive(lease);
            if (session is not null && lease is not null)
            {
                var now = timeProvider.GetUtcNow();
                // Expiry cleanup may remove the row after it was read. A conditional
                // update turns that race into an expired session instead of a 500.
                var updated = await db.MesSessionLeases.Where(x => x.Id == lease.Id &&
                    x.RevokedAt == null && x.ExpiresAt > now)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastUsedAt, now), cancellationToken);
                if (updated == 0) session = null;
            }
        }
        if (required && session is null)
            throw new MesArchiveException("MES_SESSION_REQUIRED", StatusCodes.Status401Unauthorized);
        return session;
    }

    public async Task<StoredMesSession?> GetLatestActiveAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var leases = await db.MesSessionLeases.Where(x => x.RevokedAt == null && x.ExpiresAt > now)
            .OrderByDescending(x => x.LastUsedAt).Take(5).ToListAsync(cancellationToken);
        foreach (var lease in leases)
        {
            var session = ReadActive(lease);
            if (session is not null && !string.IsNullOrWhiteSpace(session.AccessToken) &&
                (session.AccessTokenExpiresAt ?? session.Details.ExpiresAt) > now) return session;
        }
        return null;
    }

    public async Task LogoutAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (context.Request.Cookies.TryGetValue(CookieName, out var key))
        {
            var hash = Hash(key);
            var now = timeProvider.GetUtcNow();
            await db.MesSessionLeases.Where(x => x.SessionKeyHash == hash)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), cancellationToken);
        }
        context.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
    }

    public async Task RevokeAsync(StoredMesSession session, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await db.MesSessionLeases.Where(x => x.RevokedAt == null &&
            x.EmployeeId == session.Details.EmployeeId && x.ExpiresAt == session.Details.ExpiresAt)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), cancellationToken);
    }

    private StoredMesSession? ReadActive(MesSessionLease? lease)
    {
        if (lease is null || lease.RevokedAt is not null || lease.ExpiresAt <= timeProvider.GetUtcNow()) return null;
        try
        {
            using var document = JsonDocument.Parse(_protector.Unprotect(lease.ProtectedSession));
            var root = document.RootElement;
            var enveloped = root.TryGetProperty("session", out var storedSession);
            var json = (enveloped ? storedSession : root).Clone();
            var accessToken = enveloped && root.TryGetProperty("accessToken", out var token)
                ? token.GetString() : null;
            DateTimeOffset? expiresAt = enveloped && root.TryGetProperty("accessTokenExpiresAt", out var expiry) &&
                expiry.TryGetDateTimeOffset(out var expires) ? expires : null;
            var details = json.Deserialize<MesSession>();
            return details is { IsActive: true } && details.ExpiresAt > timeProvider.GetUtcNow()
                ? new StoredMesSession(details, json, accessToken, expiresAt) : null;
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException) { return null; }
    }

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    private static CookieOptions CookieOptions(HttpContext context, DateTimeOffset expiresAt) => new()
    {
        HttpOnly = true, Secure = context.Request.IsHttps, SameSite = SameSiteMode.Lax,
        Expires = expiresAt, IsEssential = true, Path = "/"
    };
}
