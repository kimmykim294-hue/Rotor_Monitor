namespace RotorMonitor.Api.Domain;

public sealed class MachineState
{
    public long Id { get; set; }
    public string MachineId { get; set; } = "";
    public string Status { get; set; } = MachineStatus.Standby;
    public string? StatusMessage { get; set; }
    public string? CurrentWorkOrder { get; set; }
    public string? ProgramVersion { get; set; }
    public string? CurrentOperatorId { get; set; }
    public DateTimeOffset? LastProductionSentAt { get; set; }
    public DateTimeOffset LastHeartbeatAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
