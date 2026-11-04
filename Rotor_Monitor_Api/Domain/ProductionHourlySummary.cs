namespace RotorMonitor.Api.Domain;

public sealed class ProductionHourlySummary
{
    public long Id { get; set; }
    public DateTimeOffset BucketStart { get; set; }
    public string MachineId { get; set; } = "";
    public string WorkOrder { get; set; } = "";
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public string OperationCode { get; set; } = ProductionProcesses.ActiveBalance;
    public int PassAttempts { get; set; }
    public int FailAttempts { get; set; }
    public int Output { get; set; }
    public decimal CycleTimeTotalSeconds { get; set; }
    public int CycleTimeSamples { get; set; }
    public decimal RpmTotal { get; set; }
    public int RpmSamples { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
