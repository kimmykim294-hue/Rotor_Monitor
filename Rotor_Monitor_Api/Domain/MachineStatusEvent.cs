namespace RotorMonitor.Api.Domain;

public sealed class MachineStatusEvent
{
    public long Id { get; set; }
    public string MachineId { get; set; } = "";
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public string Status { get; set; } = MachineStatus.Calculate;
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public string? Message { get; set; }
}
