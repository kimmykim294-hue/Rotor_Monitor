namespace RotorMonitor.Api.Domain;

public static class MachineStatus
{
    public static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromMinutes(15);

    public const string Run = "RUN";
    public const string Offline = "OFFLINE";
    public const string Standby = "STANDBY";
    public const string Maintenance = "MAINTENANCE";
    public const string Calculate = "CALCULATE";
    public const string Error = "ERROR";

    public static bool TryNormalize(string? value, out string normalized)
    {
        normalized = (value ?? "").Trim().ToUpperInvariant() switch
        {
            "RUN" or "RUNNING" or "ONLINE" => Run,
            "OFFLINE" => Offline,
            "STANDBY" or "IDLE" or "IDEL" => Standby,
            "MAINTENANCE" => Maintenance,
            "CALCULATE" or "CALCULAT" => Calculate,
            "ERROR" or "ALARM" => Error,
            _ => ""
        };
        return normalized.Length > 0;
    }

    public static string NormalizeOrStandby(string? value) =>
        TryNormalize(value, out var normalized) ? normalized : Standby;
}
