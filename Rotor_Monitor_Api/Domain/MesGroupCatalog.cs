namespace RotorMonitor.Api.Domain;

public sealed class MesGroupCatalog
{
    public long Id { get; set; }
    public string GroupName { get; set; } = "";
    public string? ProcessType { get; set; }
    public string Status { get; set; } = "UNMAPPED";
    public string? UpdatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
