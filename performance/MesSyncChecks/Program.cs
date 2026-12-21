using RotorMonitor.Api.MES.Services;
using System.IdentityModel.Tokens.Jwt;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RotorMonitor.Api.Domain;


var now = DateTimeOffset.UtcNow;
var type = typeof(MesSessionStore).Assembly.GetType("RotorMonitor.Api.MES.Services.MesSyncCredentials")!;
var parseLogin = type.GetMethod("FromLoginResponse", BindingFlags.Static | BindingFlags.NonPublic)!;
var jwt = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(expires: now.AddHours(1).UtcDateTime));
foreach (var name in new[] { "token", "accessToken", "access_token", "jwtToken" })
{
    var body = JsonSerializer.Serialize(new { data = new Dictionary<string, string> { [name] = jwt } });
    var credentials = parseLogin.Invoke(null, [body, now])!;
    using var session = JsonDocument.Parse("""{"token":"mes-test-token","plant":"DET6"}""");
    using var request = (HttpRequestMessage)type.GetMethod("CreateRequest", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(credentials, [new[] { "36226013525" }, session.RootElement])!;
    Check(request.Headers.Authorization?.Scheme == "Bearer" && request.Headers.Authorization.Parameter == jwt,
        $"{name}: bearer header");
    using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
    Check(payload.RootElement.GetProperty("moList")[0].GetString() == "36226013525" &&
        payload.RootElement.GetProperty("session").GetProperty("token").GetString() == "mes-test-token",
        $"{name}: work order and original MES session");
}
foreach (var body in new[] { "{}", "{\"token\":\"not-a-jwt\"}",
    JsonSerializer.Serialize(new { token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(expires: now.AddMinutes(-1).UtcDateTime)) }) })
{
    try { parseLogin.Invoke(null, [body, now]); throw new Exception("Invalid token accepted"); }
    catch (TargetInvocationException e) when (e.InnerException is MesArchiveException) { }
}

using var response = JsonDocument.Parse("""
{"success":true,"data":[
 {"mo_NUMBER":"36226013525","group_NAME":"MAIN_INS_LINK","pass_QTY":"4014"},
 {"mo_NUMBER":"36226013525","group_NAME":"BALANCING","pass_QTY":"2099","total_PASS_QTY":"9999"},
 {"mo_NUMBER":"another-wo","group_NAME":"BALANCING","pass_QTY":42}]}
""");
var rows = (Dictionary<string, int>)typeof(MesProductionSyncService)
    .GetMethod("Parse", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [response.RootElement])!;
Check(rows["36226013525\u001fBALANCING"] == 2099, "Use pass_QTY for the exact WO and group, not totals or another route");

var protection = new EphemeralDataProtectionProvider();
var protector = protection.CreateProtector("RotorMonitor.MesSession.v1");
var store = new MesSessionStore(null!, null!, protection, TimeProvider.System);
var readActive = typeof(MesSessionStore).GetMethod("ReadActive", BindingFlags.Instance | BindingFlags.NonPublic)!;
var sessionJson = JsonSerializer.SerializeToElement(new { token = "mes-test-token", isActive = true, expiresAt = now.AddHours(2) });
foreach (var envelope in new[] { false, true })
{
    var plaintext = envelope
        ? JsonSerializer.Serialize(new { session = sessionJson, accessToken = jwt, accessTokenExpiresAt = now.AddHours(1) })
        : sessionJson.GetRawText();
    var lease = new MesSessionLease { ExpiresAt = now.AddHours(2), ProtectedSession = protector.Protect(plaintext) };
    var stored = (StoredMesSession?)readActive.Invoke(store, [lease]);
    Check(stored?.Details.Token == "mes-test-token", "Read legacy and encrypted envelope sessions");
    Check(stored!.AccessToken == (envelope ? jwt : null), "Restore bearer only from encrypted envelope");
    lease.RevokedAt = now;
    Check(readActive.Invoke(store, [lease]) is null, "Revoked lease cannot be reused");
}
Console.WriteLine("MES sync checks passed: bearer, payload, expired/missing tokens, WO/group quantity, encrypted session compatibility and revocation.");

static void Check(bool value, string description)
{
    if (!value) throw new Exception(description);
}
