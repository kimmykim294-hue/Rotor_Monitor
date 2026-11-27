namespace RotorMonitor.Api.Domain;

public sealed class SerialLatestResult
{
    public long Id { get; set; }
    public long WorkOrderRefId { get; set; }
    public WorkOrder? WorkOrderRecord { get; set; }
    public string SerialNumber { get; set; } = "";
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public string OperationCode { get; set; } = ProductionProcesses.ActiveBalance;
    public long ProductionResultEventId { get; set; }
    public ProductionResultEvent ProductionResultEvent { get; set; } = null!;
}
