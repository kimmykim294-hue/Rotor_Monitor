namespace RotorMonitor.Api.Domain;

public sealed class WorkOrderProcessSummary
{
    public long Id { get; set; }
    public long WorkOrderRefId { get; set; }
    public WorkOrder? WorkOrderRecord { get; set; }
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public string OperationCode { get; set; } = ProductionProcesses.ActiveBalance;
    public int CurrentPassQty { get; set; }
    public int CurrentFailQty { get; set; }
    public int CurrentTestFailQty { get; set; }
    public int PassAttemptQty { get; set; }
    public int FailAttemptQty { get; set; }
    public int TestFailAttemptQty { get; set; }
    public string? MesGroupName { get; set; }
    public int? MesPassQty { get; set; }
    public DateTimeOffset? MesSyncedAt { get; set; }
    public string? MesSyncError { get; set; }
    public string Status { get; set; } = "ACTIVE";
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? PurgeAfter { get; set; }
    public DateTimeOffset? DetailRetentionStartedAt { get; set; }
    public DateTimeOffset? DetailRetentionCompletedAt { get; set; }
    public string? CompletionSource { get; set; }
    public string? CompletedBy { get; set; }
    public string? CompletionNote { get; set; }
    public DateTimeOffset? FirstResultAt { get; set; }
    public DateTimeOffset? LastResultAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
