namespace RotorMonitor.Api.Extensions;

public static class PermissionCatalog
{
    public const string AdminRole = "Admin";
    public const string RotorAdminRole = "Rotor_Admin";
    public const string EditMachineLocation = "rotor.machines.location.edit";
    public const string CloseWorkOrderProcess = "rotor.workorders.process.close";

    public static readonly IReadOnlyList<string> All = [EditMachineLocation, CloseWorkOrderProcess];
}
