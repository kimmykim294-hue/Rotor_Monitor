namespace RotorMonitor.Api.Domain;

public sealed class MachineState
{
    public long MachineRefId { get; set; }
    public Machine Machine { get; set; } = null!;
    public string Status { get; set; } = MachineStatus.Standby;
    public string? StatusMessage { get; set; }
    public long? CurrentWorkOrderRefId { get; set; }
    public WorkOrder? CurrentWorkOrderRecord { get; set; }
    public string? ProgramVersion { get; set; }
    public string? CurrentOperatorId { get; set; }
    public DateTimeOffset? LastProductionSentAt { get; set; }
    public DateTimeOffset LastHeartbeatAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
