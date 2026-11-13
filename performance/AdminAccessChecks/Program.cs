using System.Security.Claims;
using RotorMonitor.Api.Extensions;

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine($"PASS: {name}");
}
foreach (var type in new[] { "role", "roles", ClaimTypes.Role })
{
    var admin = new ClaimsPrincipal(new ClaimsIdentity([new Claim(type, "Admin")], "Bearer"));
    Check(AdminAccess.IsAdmin(admin), $"Verified Admin accepted via {type}");
    var rotorAdmin = new ClaimsPrincipal(new ClaimsIdentity([new Claim(type, "Rotor_Admin")], "Bearer"));
    Check(AdminAccess.IsAdmin(rotorAdmin), $"Verified Rotor_Admin accepted via {type}");
    var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(type, "User")], "Bearer"));
    Check(!AdminAccess.IsAdmin(user), $"Non-admin rejected via {type}");
}
Check(!AdminAccess.IsAdmin(new ClaimsPrincipal(new ClaimsIdentity([new Claim("role", "Admin")]))), "Unauthenticated Admin claim rejected");
Check(!AdminAccess.IsAdmin(new ClaimsPrincipal(new ClaimsIdentity([new Claim("name", "Admin")], "Bearer"))), "Admin username alone rejected");
Check(!AdminAccess.IsAdmin(new ClaimsPrincipal(new ClaimsIdentity([new Claim("role", "SuperAdmin")], "Bearer"))), "Other role rejected");
Check(!AdminAccess.IsAdmin(new ClaimsPrincipal(new ClaimsIdentity([new Claim("role", "Rotor_Admin")]))), "Unauthenticated Rotor_Admin rejected");
Check(!AdminAccess.IsAdmin(new ClaimsPrincipal(new ClaimsIdentity([new Claim("role", "Rotor_User")], "Bearer"))), "Rotor_User cannot edit location");
foreach (var value in new[] { "[\"User\",\"Rotor_Admin\"]", "User,Rotor_Admin", "User;Rotor_Admin", "User Rotor_Admin" })
    Check(AdminAccess.IsAdmin(new ClaimsPrincipal(new ClaimsIdentity([new Claim("roles", value)], "Bearer"))), $"Multiple roles parsed: {value}");
foreach (var type in new[] { "permission", "permissions", "scope", "scp" })
{
    var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(type, "[\"rotor.machines.location.edit\"]")], "Bearer"));
    Check(PermissionClaims.HasPermission(user, PermissionCatalog.EditMachineLocation), $"Central permission accepted via {type}");
}
Check(!PermissionClaims.HasPermission(new ClaimsPrincipal(new ClaimsIdentity([new Claim("role", "User")], "Bearer")), PermissionCatalog.EditMachineLocation), "Ordinary user without grant denied");
Check(!PermissionClaims.HasPermission(new ClaimsPrincipal(new ClaimsIdentity([new Claim("permissions", "rotor.machines.location.edit")])), PermissionCatalog.EditMachineLocation), "Anonymous permission denied");
Check(!PermissionClaims.HasPermission(new ClaimsPrincipal(new ClaimsIdentity([new Claim("permissions", "camera_gateway.cameras.manage")], "Bearer")), PermissionCatalog.EditMachineLocation), "Camera permission does not grant Rotor access");
foreach (var claimType in new[] { "unique_name", "sub", ClaimTypes.Name, ClaimTypes.NameIdentifier })
{
    var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, "Admin"), new Claim(claimType, "operator-1")], "Bearer", "unique_name", "role"));
    Check(PermissionClaims.HasPermission(principal, PermissionCatalog.CloseWorkOrderProcess) && UserIdentity.Actor(principal) == "operator-1",
        $"Admin close permission and audit identity supported via {claimType}");
}
Check(UserIdentity.Actor(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "operator-1")]))) == null,
    "Anonymous identity cannot supply a completion actor");
