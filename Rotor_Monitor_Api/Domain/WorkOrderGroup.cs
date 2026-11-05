namespace RotorMonitor.Api.Domain;

public sealed class WorkOrderGroup
{
    public string WorkOrder { get; set; } = "";
    public string ProcessType { get; set; } = "";
    public string GroupName { get; set; } = "";
    public int? MesPassQty { get; set; }
    public DateTimeOffset? MesSyncedAt { get; set; }
    public DateTimeOffset? MesAttemptedAt { get; set; }
    public string? MesSyncError { get; set; }
}

public sealed class WorkOrderGroupMachine
{
    public string WorkOrder { get; set; } = "";
    public string ProcessType { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string MachineId { get; set; } = "";
    public string MachineName { get; set; } = "";
    public long LastEventId { get; set; }
    public int PassQty { get; set; }
}
