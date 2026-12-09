using System.Text.Json.Serialization;
using System.ComponentModel.DataAnnotations.Schema;

namespace RotorMonitor.Api.Domain;

public sealed class ModelProfile
{
    public long Id { get; set; }
    public string ModelName { get; set; } = "";
    public string? ModelDescription { get; set; }
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public string Status { get; set; } = "DRAFT";
    public string SourceType { get; set; } = "MANUAL";
    [NotMapped]
    public string? SourceWorkOrder
    {
        get => SourceWorkOrderFallback == "" ? null : SourceWorkOrderFallback ?? SourceOrder?.WorkOrderNumber;
        set => SourceWorkOrderFallback = value ?? "";
    }
    [JsonIgnore]
    public string? SourceWorkOrderFallback { get; set; }
    [JsonIgnore]
    public long? SourceWorkOrderId { get; set; }
    [JsonIgnore]
    public WorkOrder? SourceOrder { get; set; }
    public string? CreatedBy { get; set; }
    public string? ConfirmedBy { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    [NotMapped]
    public bool IsActive => Status != "INACTIVE";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<ModelProfileRoute> Routes { get; set; } = [];
}

public sealed class ModelProfileRoute
{
    public long Id { get; set; }
    public long ModelProfileId { get; set; }
    [JsonIgnore]
    public ModelProfile? ModelProfile { get; set; }
    [NotMapped]
    public string GroupName
    {
        get => GroupNameFallback ?? MesGroup?.GroupName ?? "";
        set => GroupNameFallback = value;
    }
    [JsonIgnore]
    public string? GroupNameFallback { get; set; }
    [JsonIgnore]
    public long? MesGroupId { get; set; }
    [JsonIgnore]
    public MesGroupCatalog? MesGroup { get; set; }
    public string? RouteCode { get; set; }
    public string? RouteName { get; set; }
    public int? StepSequence { get; set; }
    public string? PartNoCondition { get; set; }
    public string? PartNameCondition { get; set; }
    public string? LineName { get; set; }
    public string? SectionName { get; set; }
    public string? StationName { get; set; }
    public string? BalanceType => RotorPartRules.Classify(PartNameCondition) switch
    {
        RotorPartKind.Single => "Single",
        RotorPartKind.Front or RotorPartKind.Rear => "Twin",
        _ => null
    };
    public bool IsActive { get; set; } = true;
}
