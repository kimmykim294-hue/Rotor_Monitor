namespace RotorMonitor.Api.Domain;

public sealed class WorkOrderProductionScope
{
    public long Id { get; set; }
    public string WorkOrder { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string StationName { get; set; } = "";
    public string LineName { get; set; } = "";
    public string MachineId { get; set; } = "";
    public DateTimeOffset FirstResultAt { get; set; }
    public DateTimeOffset LastResultAt { get; set; }
    public long ResultCount { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
