namespace RotorMonitor.Api.Domain;

public sealed class Machine
{
    public long Id { get; set; }
    public string MachineId { get; set; } = "";
    public string MachineName { get; set; } = "";
    public string? DeviceName { get; set; }
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public DateTimeOffset? ProcessChangedAt { get; set; }
    public DateTimeOffset? LastProcessHeartbeatAt { get; set; }
    public string? Location { get; set; }
    public long CalibrationRequestCount { get; set; }
    public DateTimeOffset? LastCalibrationRequestedAt { get; set; }
    public long AlarmCount { get; set; }
    public DateTimeOffset? LastAlarmAt { get; set; }
    public long MaintenanceCount { get; set; }
    public DateTimeOffset? LastMaintenanceAt { get; set; }
    public string? GroupName { get; set; }
    public string? LineName { get; set; }
    public string? StationName { get; set; }
    public string? MacAddress { get; set; }
    public bool IsActive { get; set; } = true;
    public string RegistrationSource { get; set; } = "BALANCE_RESULT";
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
