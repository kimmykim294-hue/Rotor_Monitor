namespace RotorMonitor.Api.Domain;

public sealed class PlanningScheduleReceipt
{
    public long SourceScheduleId { get; set; }
    public long? WorkOrderRefId { get; set; }
    public WorkOrder? WorkOrderRecord { get; set; }
    public string WorkOrderNumber { get; set; } = "";
    public short Outcome { get; set; } = PlanningScheduleReceiptOutcomes.Consumed;
    public byte[] RevisionFingerprint { get; set; } = [];
    public DateTimeOffset SourceUpdatedAt { get; set; }
    public DateTimeOffset ClosedAt { get; set; }
    public DateTimeOffset PurgeAfter { get; set; }
}

public static class PlanningScheduleReceiptOutcomes
{
    public const short Consumed = 1;
    public const short ExpiredUnused = 2;
    public const short ExpiredIncomplete = 3;
}
