namespace RotorMonitor.Api.Domain;

public sealed class WorkOrderShiftSummary
{
    public long Id { get; set; }
    public string WorkOrder { get; set; } = "";
    public string Shift { get; set; } = "";
    public int PassAttempts { get; set; }
    public int FailAttempts { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
