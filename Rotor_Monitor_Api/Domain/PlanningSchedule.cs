namespace RotorMonitor.Api.Domain;

public enum ScheduleFlag : short { Unknown, Unproduced, InProduction, Closed, Paused }

public sealed class PlanningSchedule
{
    public long Id { get; set; }
    public long SourceScheduleId { get; set; }
    public ScheduleFlag? Flag { get; set; }
    public string ScheduleNo { get; set; } = "";
    public string SourceType { get; set; } = "PLANNING";
    public long? WorkOrderRefId { get; set; }
    public WorkOrder? WorkOrderRecord { get; set; }
    public string WorkOrderNumber { get; set; } = "";
    public string Model { get; set; } = "";
    public int TargetQtySnapshot { get; set; }
    public string LineCode { get; set; } = "";
    public string? RouteCode { get; set; }
    public DateTimeOffset DpsStartDate { get; set; }
    public DateTimeOffset? MesStartDate { get; set; }
    public DateTimeOffset SourceUpdatedAt { get; set; }
    public DateTimeOffset LastSyncedAt { get; set; }
    public string PreparationStatus { get; set; } = "DISCOVERED";
    public bool PartTargetsReady { get; set; }
    public bool ModelProfileFound { get; set; }
    public bool ProfileRouteReady { get; set; }
    public bool ReadyForProduction { get; set; }
    public bool ReadyForMesDelivery { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset? PreparedAt { get; set; }
    public DateTimeOffset? NextRetryAt { get; set; }
    public DateTimeOffset? ExpiredAt { get; set; }
    public int AttemptCount { get; set; }
}
