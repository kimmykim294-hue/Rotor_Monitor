namespace RotorMonitor.Api.Domain;

public sealed class MachineActivityEvent
{
    public long Id { get; set; }
    public string MachineId { get; set; } = "";
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public string EventType { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public string? WorkOrder { get; set; }
    public string? PreviousWorkOrder { get; set; }
    public string? OperatorId { get; set; }
    public string? PreviousOperatorId { get; set; }
    public Guid? SourceResultEventId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
