namespace RotorMonitor.Api.Monitoring.Services;

public static class MachineDisplayName
{
    // Heartbeats may report UNKNOWN before the machine application loads its configuration.
    // Preserve a real name, while still allowing intentional renames from either source.
    public static string Resolve(string? existing, string? incoming, string machineId) =>
        IsKnown(incoming) ? incoming!.Trim() : IsKnown(existing) ? existing!.Trim() : machineId;

    private static bool IsKnown(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !string.Equals(value.Trim(), "UNKNOWN", StringComparison.OrdinalIgnoreCase);
}
