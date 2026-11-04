using System.Security.Claims;

namespace RotorMonitor.Api.Extensions;

public static class AdminAccess
{
    public static bool IsAdmin(ClaimsPrincipal user) =>
        GetRoles(user).Any(role =>
            string.Equals(role, PermissionCatalog.AdminRole, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(role, PermissionCatalog.RotorAdminRole, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyCollection<string> GetRoles(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated != true ? [] : user.Claims
            .Where(claim => new[] { "role", "roles", ClaimTypes.Role }.Contains(claim.Type, StringComparer.OrdinalIgnoreCase))
            .SelectMany(claim => ClaimValueParser.Split(claim.Value))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
