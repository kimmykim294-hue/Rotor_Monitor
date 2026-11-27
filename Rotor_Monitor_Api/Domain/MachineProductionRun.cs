namespace RotorMonitor.Api.Domain;

public sealed class MachineProductionRun
{
    public long Id { get; set; }
    public long MachineRefId { get; set; }
    public Machine? Machine { get; set; }
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public long WorkOrderRefId { get; set; }
    public WorkOrder? WorkOrderRecord { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public DateTimeOffset LastResultAt { get; set; }
    public int PassAttempts { get; set; }
    public int FailAttempts { get; set; }
    public int TestFailAttempts { get; set; }
}

public sealed class MachineProductionRunOperator
{
    public long Id { get; set; }
    public long MachineProductionRunId { get; set; }
    public string OperatorId { get; set; } = "";
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public int ResultCount { get; set; }
}
