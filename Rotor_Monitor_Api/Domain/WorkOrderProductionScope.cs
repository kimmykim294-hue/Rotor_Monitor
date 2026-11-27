namespace RotorMonitor.Api.Domain;

public sealed class WorkOrderProductionScope
{
    public long Id { get; set; }
    public long WorkOrderRefId { get; set; }
    public WorkOrder WorkOrderRecord { get; set; } = null!;
    public string GroupName { get; set; } = "";
    public string StationName { get; set; } = "";
    public string LineName { get; set; } = "";
    public long MachineRefId { get; set; }
    public Machine Machine { get; set; } = null!;
    public DateTimeOffset FirstResultAt { get; set; }
    public DateTimeOffset LastResultAt { get; set; }
    public long ResultCount { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
