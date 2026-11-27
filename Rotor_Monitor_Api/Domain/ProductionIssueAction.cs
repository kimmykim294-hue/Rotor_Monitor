namespace RotorMonitor.Api.Domain;

public sealed class ProductionIssueAction
{
    public long Id { get; set; }
    public long ProductionIssueId { get; set; }
    public DateTimeOffset At { get; set; }
    public string Action { get; set; } = "";
    public string Actor { get; set; } = "";
    public string? Note { get; set; }
    public Guid? EventId { get; set; }
    public long? EventRefId { get; set; }
    public string? WorkOrder { get; set; }
    public long? WorkOrderRefId { get; set; }
}
