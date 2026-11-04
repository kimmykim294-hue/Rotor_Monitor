namespace RotorMonitor.Api.Domain;

public sealed class WorkOrder
{
    public long Id { get; set; }
    public string WorkOrderNumber { get; set; } = "";
    public string Model { get; set; } = "";
    public int TargetQty { get; set; }
    public int ActualQty { get; set; }
    public int CurrentPassQty { get; set; }
    public int CurrentFailQty { get; set; }
    public int PassAttemptQty { get; set; }
    public int FailAttemptQty { get; set; }
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset? FirstResultAt { get; set; }
    public DateTimeOffset? LastResultAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? PurgeAfter { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
