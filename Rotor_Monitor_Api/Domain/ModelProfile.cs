using System.Text.Json.Serialization;

namespace RotorMonitor.Api.Domain;

public sealed class ModelProfile
{
    public long Id { get; set; }
    public string ModelName { get; set; } = "";
    public string? ModelDescription { get; set; }
    public string ProcessType { get; set; } = ProductionProcesses.ActiveBalance;
    public string Status { get; set; } = "DRAFT";
    public string SourceType { get; set; } = "MANUAL";
    public string? SourceWorkOrder { get; set; }
    public string? CreatedBy { get; set; }
    public string? ConfirmedBy { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    public bool IsActive { get; set; } = true;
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
    public string GroupName { get; set; } = "";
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
