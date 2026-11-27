namespace RotorMonitor.Api.Domain;

public sealed class ProductionIssue
{
    public long Id { get; set; }
    public long MachineRefId { get; set; }
    public string MachineId { get; set; } = "";
    public string? ProcessType { get; set; }
    public string WorkOrder { get; set; } = "";
    public long WorkOrderRefId { get; set; }
    public string Category { get; set; } = "";
    public string Status { get; set; } = "OPEN";
    public string? ActiveKey { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset LastResultAt { get; set; }
    public int OccurrenceCount { get; set; }
    public Guid LastEventId { get; set; }
    public long? LastEventRefId { get; set; }
    public string LastSerialNumber { get; set; } = "";
    public string? LastFailureCode { get; set; }
    public string? LastFailureMessage { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public string? AcknowledgedBy { get; set; }
    public DateTimeOffset? VerificationStartedAt { get; set; }
    public DateTimeOffset? CorrectionResultAt { get; set; }
    public Guid? CorrectionEventId { get; set; }
    public long? CorrectionEventRefId { get; set; }
    public string? CorrectionWorkOrder { get; set; }
    public long? CorrectionWorkOrderRefId { get; set; }
    public string? CorrectionSerialNumber { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public string? ResolvedBy { get; set; }
    public string? ResolutionNote { get; set; }
    public int ReopenedCount { get; set; }
}
