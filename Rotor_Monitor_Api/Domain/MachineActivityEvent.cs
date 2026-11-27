namespace RotorMonitor.Api.Domain;

public sealed class MachineActivityEvent
{
    public long Id { get; set; }
    public long MachineRefId { get; set; }
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public string EventType { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public long WorkOrderRefId { get; set; }
    public long? PreviousWorkOrderRefId { get; set; }
    public string? OperatorId { get; set; }
    public string? PreviousOperatorId { get; set; }
    public Guid? SourceResultEventId { get; set; }
    public long? SourceResultEventRefId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
