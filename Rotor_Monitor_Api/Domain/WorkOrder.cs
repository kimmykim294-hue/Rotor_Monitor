namespace RotorMonitor.Api.Domain;

public sealed class WorkOrder
{
    public long Id { get; set; }
    public string WorkOrderNumber { get; set; } = "";
    public string Model { get; set; } = "";
    public int TargetQty { get; set; }
    public string Status { get; set; } = "ACTIVE";
    // Expired processes cannot be recreated while this WO still retains another process.
    public short PurgedProcessMask { get; set; }
    public DateTimeOffset? FirstResultAt { get; set; }
    public DateTimeOffset? LastResultAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? PurgeAfter { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
