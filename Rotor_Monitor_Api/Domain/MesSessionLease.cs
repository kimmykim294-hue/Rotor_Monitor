namespace RotorMonitor.Api.Domain;

public sealed class MesSessionLease
{
    public long Id { get; set; }
    public string SessionKeyHash { get; set; } = "";
    public string ProtectedSession { get; set; } = "";
    public string EmployeeId { get; set; } = "";
    public string Plant { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}
