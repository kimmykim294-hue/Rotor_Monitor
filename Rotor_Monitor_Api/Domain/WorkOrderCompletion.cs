namespace RotorMonitor.Api.Domain;

public static class WorkOrderCompletion
{
    public static bool IsTargetReachedAlarm(string? status, string? message) =>
        MachineStatus.TryNormalize(status, out var normalized) && normalized == MachineStatus.Error &&
        string.Equals(message?.Trim(), "Target Reached (Full)", StringComparison.OrdinalIgnoreCase);
}
