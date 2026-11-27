namespace RotorMonitor.Api.Domain;

// Durable membership and production context, independent of the computer's current assignment.
public sealed class MachineProcessState
{
    public long MachineRefId { get; set; }
    public string ProcessType { get; set; } = "";
    public string? GroupName { get; set; }
    public string? LineName { get; set; }
    public string? StationName { get; set; }
    public long? CurrentWorkOrderRefId { get; set; }
    public Machine Machine { get; set; } = null!;
    public WorkOrder? CurrentWorkOrderRecord { get; set; }
    public string? ProgramVersion { get; set; }
    public string? CurrentOperatorId { get; set; }
    public DateTimeOffset? LastProductionSentAt { get; set; }
    public DateTimeOffset? LastResultAt { get; set; }
    public long CalibrationRequestCount { get; set; }
    public long AlarmCount { get; set; }
    public long MaintenanceCount { get; set; }
    public DateTimeOffset? LastCalibrationRequestedAt { get; set; }
    public DateTimeOffset? LastAlarmAt { get; set; }
    public DateTimeOffset? LastMaintenanceAt { get; set; }
}

public sealed class MachineProcessChange
{
    public long Id { get; set; }
    public long MachineRefId { get; set; }
    public string PreviousProcessType { get; set; } = "";
    public string ProcessType { get; set; } = "";
    public DateTimeOffset ChangedAt { get; set; }
}
