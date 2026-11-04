using System.Security.Claims;

namespace RotorMonitor.Api.Extensions;

public static class PermissionClaims
{
    public static bool HasPermission(ClaimsPrincipal user, string permission) =>
        user.Identity?.IsAuthenticated == true &&
        PermissionCatalog.All.Contains(permission, StringComparer.OrdinalIgnoreCase) &&
        (AdminAccess.IsAdmin(user) || GetPermissions(user).Contains(permission, StringComparer.OrdinalIgnoreCase));

    public static IReadOnlyCollection<string> GetPermissions(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated != true ? [] : user.Claims
            .Where(claim => new[] { "permission", "permissions", "scope", "scp" }.Contains(claim.Type, StringComparer.OrdinalIgnoreCase))
            .SelectMany(claim => ClaimValueParser.Split(claim.Value))
            .Where(value => PermissionCatalog.All.Contains(value, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray();
}
