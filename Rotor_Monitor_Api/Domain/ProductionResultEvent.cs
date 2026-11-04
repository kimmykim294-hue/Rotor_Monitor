namespace RotorMonitor.Api.Domain;

public sealed class ProductionResultEvent
{
    public long Id { get; set; }
    public Guid EventId { get; set; }
    public int SchemaVersion { get; set; } = 1;
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public string OperationCode { get; set; } = ProductionProcesses.ActiveBalance;
    public DateTimeOffset ResultAt { get; set; }
    public DateTimeOffset SentAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public string MachineId { get; set; } = "";
    public string MachineName { get; set; } = "";
    public string? GroupName { get; set; }
    public string? LineName { get; set; }
    public string? StationName { get; set; }
    public string? OperatorId { get; set; }
    public string? MacAddress { get; set; }
    public string WorkOrder { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public int AttemptNo { get; set; }
    public string Result { get; set; } = "";
    public string Disposition { get; set; } = "PRODUCTION";
    public decimal? CycleTimeSeconds { get; set; }
    public string? FailureCode { get; set; }
    public string? FailureMessage { get; set; }
    public string? FailedStep { get; set; }
    public BalanceResultDetail? BalanceDetails { get; set; }
    public string? SubProgram { get; set; }
    public string? SubProgramVersion { get; set; }
    public string? PartNo { get; set; }
    public string? PartName { get; set; }
    public string? ItemLogId { get; set; }
    public string? InlineCkbmId { get; set; }
    public string? KpidCkbmId { get; set; }
    public string JigIdsJson { get; set; } = "[]";
    public string? PointInspection { get; set; }
    public string? SourceLogId { get; set; }
    public string? TestItemFilePath { get; set; }
    public string? LogDataFilePath { get; set; }
    public string Shift { get; set; } = "UNASSIGNED";
}
