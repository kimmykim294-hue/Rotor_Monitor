namespace RotorMonitor.Api.Domain;

public sealed class WorkOrderGroup
{
    public long WorkOrderRefId { get; set; }
    public WorkOrder WorkOrderRecord { get; set; } = null!;
    public string ProcessType { get; set; } = "";
    public string GroupName { get; set; } = "";
    public int? MesPassQty { get; set; }
    public DateTimeOffset? MesSyncedAt { get; set; }
    public DateTimeOffset? MesAttemptedAt { get; set; }
    public string? MesSyncError { get; set; }
}

public sealed class WorkOrderGroupMachine
{
    public long WorkOrderRefId { get; set; }
    public WorkOrder WorkOrderRecord { get; set; } = null!;
    public string ProcessType { get; set; } = "";
    public string GroupName { get; set; } = "";
    public long MachineRefId { get; set; }
    public Machine Machine { get; set; } = null!;
    public long LastEventId { get; set; }
    public long? LastEventRefId { get; set; }
    public int PassQty { get; set; }
}
