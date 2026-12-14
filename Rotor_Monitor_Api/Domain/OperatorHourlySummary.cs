namespace RotorMonitor.Api.Domain;

public sealed class OperatorHourlySummary
{
    public long Id { get; set; }
    public DateTimeOffset BucketStart { get; set; }
    public string OperatorId { get; set; } = "UNASSIGNED";
    public long MachineRefId { get; set; }
    public long WorkOrderRefId { get; set; }
    public Machine Machine { get; set; } = null!;
    public WorkOrder WorkOrderRecord { get; set; } = null!;
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public int PassAttempts { get; set; }
    public int MaterialFailAttempts { get; set; }
    public int TestFailAttempts { get; set; }
    public int Output { get; set; }
    public decimal CycleTimeTotalSeconds { get; set; }
    public int CycleTimeSamples { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
