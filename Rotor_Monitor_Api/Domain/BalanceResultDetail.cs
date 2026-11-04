namespace RotorMonitor.Api.Domain;

public sealed class BalanceResultDetail
{
    public long ProductionResultEventId { get; set; }
    public ProductionResultEvent ProductionResultEvent { get; set; } = null!;
    public decimal? P1Mass { get; set; }
    public decimal? P1Phase { get; set; }
    public decimal? P2Mass { get; set; }
    public decimal? P2Phase { get; set; }
    public decimal? StMass { get; set; }
    public decimal? StPhase { get; set; }
    public decimal? Vib1 { get; set; }
    public decimal? VibP1 { get; set; }
    public decimal? Vib2 { get; set; }
    public decimal? VibP2 { get; set; }
    public decimal? RpmRef { get; set; }
    public decimal? RpmMax { get; set; }
    public decimal? RpmMin { get; set; }
}
