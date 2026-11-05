using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using RotorMonitor.Api.Extensions;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Services;

// Isolated loopback test host: no application startup, database or MES connection.
using var key = RSA.Create(2048);
string Token(string role, RSA? signer = null, bool expired = false) => new JwtSecurityTokenHandler().WriteToken(
    new JwtSecurityToken(claims: [new Claim("role", role)],
        expires: DateTime.UtcNow.AddMinutes(expired ? -5 : 10),
        signingCredentials: new SigningCredentials(new RsaSecurityKey(signer ?? key), SecurityAlgorithms.RsaSha256)));

foreach (var (environment, enabled) in new[] { ("Production", true), ("Development", true), ("Production", false) })
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment, Args = [] });
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Swagger:Enabled"] = enabled.ToString() });
    builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen();
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = false, ValidateAudience = false, ValidateLifetime = true,
            IssuerSigningKey = new RsaSecurityKey(key), ValidateIssuerSigningKey = true, ClockSkew = TimeSpan.Zero
        };
        options.Events = new JwtBearerEvents { OnMessageReceived = context => { SwaggerAccess.ReadDocumentationToken(context); return Task.CompletedTask; } };
    });
    builder.Services.AddAuthorization(options => options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    await using var app = builder.Build();
    app.UseAuthentication();
    app.UseConfiguredSwagger();
    app.UseAuthorization();
    app.MapGet("/business", () => "Protected business endpoint").RequireAuthorization();
    await app.StartAsync();
    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(address) };
    async Task<HttpResponseMessage> Request(string path, string? token = null, string? cookie = null, bool post = false)
    {
        using var request = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, path);
        if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (cookie != null) request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request);
    }
    if (!enabled)
    {
        using var disabled = await Request("/swagger/v1/swagger.json", Token("Admin"));
        Check(disabled.StatusCode == HttpStatusCode.NotFound, "Disabled Swagger must not expose documentation");
    }
    else if (environment == "Development")
    {
        using var development = await Request("/swagger/v1/swagger.json");
        Check(development.IsSuccessStatusCode, "Development Swagger should be available");
    }
    else
    {
        using var anonymous = await Request("/swagger/index.html");
        Check(anonymous.StatusCode == HttpStatusCode.Redirect && anonymous.Headers.Location?.ToString() == "/swagger-access", "Anonymous UI redirects to login");
        using var json = await Request("/swagger/v1/swagger.json");
        Check(json.StatusCode == HttpStatusCode.Unauthorized, "Anonymous JSON must be protected");
        using var page = await Request("/swagger-access");
        Check(page.IsSuccessStatusCode && page.Headers.Contains("Content-Security-Policy"), "Login page is accessible with CSP");
        foreach (var path in new[] { "/swagger/index.html", "/swagger/v1/swagger.json", "/swagger/swagger-ui-bundle.js" })
        {
            using var denied = await Request(path, Token("Operator"));
            Check(denied.StatusCode == HttpStatusCode.Forbidden, "Non-admin must not access " + path);
        }
        using var forbiddenSession = await Request("/swagger-access/session", Token("Operator"), post: true);
        Check(forbiddenSession.StatusCode == HttpStatusCode.Forbidden, "Non-admin cannot obtain cookie");
        using var invalidKey = RSA.Create(2048);
        foreach (var token in new[] { Token("Admin", invalidKey), Token("Admin", expired: true) })
        {
            using var invalid = await Request("/swagger-access/session", token, post: true);
            Check(invalid.StatusCode == HttpStatusCode.Unauthorized, "Forged/expired Admin token must be rejected");
        }
        foreach (var role in new[] { "Admin", "Rotor_Admin" })
        {
            using var access = await Request("/swagger-access/session", Token(role), post: true);
            Check(access.StatusCode == HttpStatusCode.NoContent, role + " can obtain docs session");
            var setCookie = access.Headers.GetValues("Set-Cookie").Single();
            Check(setCookie.Contains("httponly", StringComparison.OrdinalIgnoreCase) && setCookie.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase), "Cookie safeguards");
            var cookie = setCookie.Split(';')[0];
            using var authorized = await Request("/swagger/v1/swagger.json", cookie: cookie);
            Check(authorized.IsSuccessStatusCode, "Admin cookie opens documentation");
            using var business = await Request("/business", cookie: cookie);
            Check(business.StatusCode == HttpStatusCode.Unauthorized, "Docs cookie must not authorize business APIs");
            using var renewed = await Request("/swagger-access/session", cookie: cookie, post: true);
            Check(renewed.StatusCode == HttpStatusCode.Unauthorized, "Docs cookie cannot renew itself");
        }
        using var tampered = await Request("/swagger/v1/swagger.json", cookie: SwaggerAccess.CookieName + "=invalid");
        Check(tampered.StatusCode == HttpStatusCode.Unauthorized, "Invalid cookie rejected");
    }
    await app.StopAsync();
}
var scopes = new NoScopes();
using var worker = new MesProductionSyncWorker(scopes, Options.Create(new MesArchiveOptions { ProductionSyncEnabled = false }),
    new MesProductionSyncTrigger(), NullLogger<MesProductionSyncWorker>.Instance);
await worker.StartAsync(default);
await worker.StopAsync(default);
Check(scopes.Calls == 0, "Disabled worker must not create a scope even if errors are caught");
Console.WriteLine("PASS: environment Swagger switch; Admin roles; anonymous/non-admin/forged/expired token rejection; cookie isolation; disabled MES worker never creates a DB scope.");

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
sealed class NoScopes : IServiceScopeFactory
{
    public int Calls { get; private set; }
    public IServiceScope CreateScope() { Calls++; throw new Exception("Disabled worker attempted to create a database scope"); }
}
