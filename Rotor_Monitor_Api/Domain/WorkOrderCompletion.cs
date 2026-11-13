namespace RotorMonitor.Api.Domain;

public static class WorkOrderCompletion
{
    public static bool IsTargetReachedAlarm(string? status, string? message) =>
        MachineStatus.TryNormalize(status, out var normalized) && normalized == MachineStatus.Error &&
        (string.Equals(message?.Trim(), "Target Reached (Full)", StringComparison.OrdinalIgnoreCase) ||
         IsMoNotInlineOrClosed(message));

    public static bool IsMoNotInlineOrClosed(string? message)
    {
        var text = message?.Trim();
        if (text?.StartsWith("FAIL:", StringComparison.OrdinalIgnoreCase) == true)
            text = text[5..].Trim();
        return string.Equals(text, "MO IS NOT INLINE OR CLOSED", StringComparison.OrdinalIgnoreCase);
    }
}
