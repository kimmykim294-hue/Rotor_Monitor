namespace RotorMonitor.Api.Domain;

public sealed class SerialLatestResult
{
    public long Id { get; set; }
    public string WorkOrder { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public string OperationCode { get; set; } = ProductionProcesses.ActiveBalance;
    public long ProductionResultEventId { get; set; }
    public int AttemptNo { get; set; }
    public string Result { get; set; } = "";
    public string MachineId { get; set; } = "";
    public DateTimeOffset ResultAt { get; set; }
}
