namespace RotorMonitor.Api.Domain;

public sealed class ProductionResultEvent
{
    public long Id { get; set; }
    [System.ComponentModel.DataAnnotations.Schema.Column("extension_no")]
    public int? ExtensionNo { get; set; }
    public Guid EventId { get; set; }
    public int SchemaVersion { get; set; } = 1;
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public DateTimeOffset ResultAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public long MachineRefId { get; set; }
    public Machine? Machine { get; set; }
    public string? GroupName { get; set; }
    public string? LineName { get; set; }
    public string? StationName { get; set; }
    public string? OperatorId { get; set; }
    public long WorkOrderRefId { get; set; }
    public WorkOrder? WorkOrderRecord { get; set; }
    public string SerialNumber { get; set; } = "";
    public int AttemptNo { get; set; }
    public string Result { get; set; } = "";
    public string Disposition { get; set; } = "PRODUCTION";
    public decimal? CycleTimeSeconds { get; set; }
    public string? FailureCode { get; set; }
    public string? FailureMessage { get; set; }
    public string? FailedStep { get; set; }
    public BalanceResultDetail? BalanceDetails { get; set; }
    public string? PartNo { get; set; }
    public string? PartName { get; set; }
    public string Shift { get; set; } = "UNASSIGNED";
}
