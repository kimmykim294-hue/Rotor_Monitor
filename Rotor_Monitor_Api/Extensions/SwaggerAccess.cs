using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authorization;

namespace RotorMonitor.Api.Extensions;

public static class SwaggerAccess
{
    public const string CookieName = "rotor_swagger_access";
    private static ITimeLimitedDataProtector Protector(HttpContext context) => context.RequestServices
        .GetRequiredService<IDataProtectionProvider>().CreateProtector("RotorMonitor.Swagger.v1").ToTimeLimitedDataProtector();

    private static bool HasDocumentationAccess(HttpContext context)
    {
        if (!context.Request.Cookies.TryGetValue(CookieName, out var encrypted)) return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(Protector(context).Unprotect(encrypted)),
                "swagger-admin"u8);
        }
        catch (CryptographicException) { return false; }
    }

    public static WebApplication UseConfiguredSwagger(this WebApplication app)
    {
        if (!app.Configuration.GetValue("Swagger:Enabled", app.Environment.IsDevelopment())) return app;
        var adminOnly = !app.Environment.IsDevelopment();
        if (adminOnly)
        {
            app.MapGet("/swagger-access", (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["X-Frame-Options"] = "DENY";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
                context.Response.Headers.ContentSecurityPolicy = $"default-src 'none'; script-src 'nonce-{nonce}'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
                return Results.Content(LoginPage.Replace("SCRIPT_NONCE", nonce), "text/html");
            }).AllowAnonymous().ExcludeFromDescription();

            app.MapPost("/swagger-access/session", (HttpContext context) =>
            {
                // Require an explicitly supplied bearer token; documentation cookies are not accepted here.
                var header = context.Request.Headers.Authorization.ToString();
                if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return Results.Unauthorized();
                context.Response.Headers.CacheControl = "no-store";
                // Store a small, signed documentation ticket instead of the JWT. Admin JWTs can
                // contain enough permission claims that protecting the whole token exceeds the
                // browser's per-cookie size limit and causes a redirect loop.
                context.Response.Cookies.Append(CookieName, Protector(context).Protect("swagger-admin", TimeSpan.FromMinutes(20)), new CookieOptions
                {
                    HttpOnly = true, Secure = context.Request.IsHttps, SameSite = SameSiteMode.Strict,
                    Path = "/swagger", MaxAge = TimeSpan.FromMinutes(20), IsEssential = true
                });
                return Results.NoContent();
            }).RequireAuthorization(new AuthorizationPolicyBuilder().RequireAuthenticatedUser()
                .RequireAssertion(context => AdminAccess.IsAdmin(context.User)).Build()).ExcludeFromDescription();
        }

        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/swagger"))
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers["X-Frame-Options"] = "DENY";
                if (adminOnly && !HasDocumentationAccess(context))
                {
                    if (context.Request.Path.Value is "/swagger" or "/swagger/" or "/swagger/index.html")
                        context.Response.Redirect(context.Request.PathBase + "/swagger-access");
                    else context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
            }
            await next(context);
        });
        app.UseSwagger();
        app.UseSwaggerUI(options =>
        {
            options.SwaggerEndpoint("v1/swagger.json", $"Rotor Monitor API — {app.Environment.EnvironmentName}");
            options.DocumentTitle = $"[{app.Environment.EnvironmentName}] Rotor Monitor API";
            options.DisplayRequestDuration();
            options.HeadContent += ProductionResultExampleScript;
        });
        return app;
    }

    private const string ProductionResultExampleScript = """
        <script>
        document.addEventListener('click', event => {
          const button = event.target.closest?.('button.try-out__btn');
          if (!button || button.classList.contains('cancel')) return;
          const operation = button.closest('.opblock-post');
          if (operation?.querySelector('.opblock-summary-path')?.dataset.path !== '/production-results') return;

          requestAnimationFrame(() => {
            const editor = operation.querySelector('textarea.body-param__text');
            if (!editor) return;
            let body;
            try { body = JSON.parse(editor.value); }
            catch { return; }
            if (!body || typeof body !== 'object' || Array.isArray(body)) return;

            body.resultAt = new Date().toISOString();
            const setValue = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set;
            setValue.call(editor, JSON.stringify(body, null, 2));
            editor.dispatchEvent(new Event('input', { bubbles: true }));
          });
        });
        </script>
        """;

    private const string LoginPage = """
        <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>Rotor Monitor — Admin API documentation</title>
        <h1>Admin API documentation</h1>
        <p>Sign in with an Admin or Rotor_Admin account. Documentation access lasts up to 20 minutes.</p>
        <form id="login"><label>Username <input name="username" autocomplete="username" required></label>
        <label>Password <input name="password" type="password" autocomplete="current-password" required></label>
        <button id="submit">Sign in</button></form><p id="message" role="status"></p>
        <p>Swagger's Authorize button still requires a bearer token to call protected API endpoints.</p>
        <script nonce="SCRIPT_NONCE">
        const form = document.getElementById('login');
        const message = document.getElementById('message');
        function tokenIn(value) {
          if (!value || typeof value !== 'object') return '';
          for (const [key, item] of Object.entries(value))
            if (['token', 'accesstoken', 'access_token', 'jwttoken'].includes(key.toLowerCase()) && typeof item === 'string') return item;
          for (const item of Object.values(value)) { const found = tokenIn(item); if (found) return found; }
          return '';
        }
        form.addEventListener('submit', async event => {
          event.preventDefault(); document.getElementById('submit').disabled = true; message.textContent = 'Signing in…';
          try {
            const result = await fetch('./auth/login', {method:'POST', headers:{'Content-Type':'application/json'},
              body:JSON.stringify({username:form.elements.username.value, password:form.elements.password.value})});
            if (!result.ok) throw new Error('Sign-in failed (' + result.status + ').');
            const token = tokenIn(await result.json());
            if (!token) throw new Error('No access token returned.');
            const access = await fetch('./swagger-access/session', {method:'POST', headers:{Authorization:'Bearer ' + token}});
            if (!access.ok) throw new Error(access.status === 403 ? 'Admin access is required.' : 'Unable to authorize documentation access.');
            location.replace('./swagger/index.html');
          } catch (error) { message.textContent = error.message; }
          finally { form.elements.password.value = ''; document.getElementById('submit').disabled = false; }
        });
        </script></html>
        """;
}
