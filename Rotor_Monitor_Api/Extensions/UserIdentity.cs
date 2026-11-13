using System.Security.Claims;

namespace RotorMonitor.Api.Extensions;

public static class UserIdentity
{
    // JwtBearer may map unique_name/sub to the standard .NET claim types.
    // Resolve audit identity only from the authenticated principal.
    public static string? Actor(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true) return null;
        return new[] { user.Identity.Name, user.FindFirst("unique_name")?.Value,
            user.FindFirst(ClaimTypes.Name)?.Value, user.FindFirst("sub")?.Value,
            user.FindFirst(ClaimTypes.NameIdentifier)?.Value }
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
    }
}
