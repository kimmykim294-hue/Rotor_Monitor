using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace RotorMonitor.Api.Contracts;

public sealed record ProductionResultRequest(
    [Required] Guid EventId,
    DateTimeOffset ResultAt,
    [Required] MachinePayload Machine,
    [Required] ProductionPayload Production,
    [Required] ProductionResultPayload BalanceResult,
    [MaxLength(50)] string? ProcessType = null,
    [DefaultValue(1), Range(1, 1, ErrorMessage = "schemaVersion must be 1.")] int SchemaVersion = 1);

public sealed record MachinePayload(
    [Required, MaxLength(100)] string MachineId,
    [Required, MaxLength(150)] string MachineName,
    [MaxLength(100)] string? LineName,
    [MaxLength(100)] string? OperatorId,
    [Required, MaxLength(50)] string MacAddress);

public sealed record ProductionPayload(
    [Required, MaxLength(100)] string WorkOrder,
    [Required, MaxLength(200)] string SerialNumber,
    [MaxLength(100)] string? PartNo,
    [MaxLength(300)] string? PartName);

public sealed record ProductionResultPayload(
    [Required] string Result,
    decimal? CycleTimeSeconds,
    FailurePayload? Failure,
    MeasurementsPayload? Measurements);

public sealed record MeasurementsPayload(
    [property: JsonPropertyName("P1_mass")] decimal? P1Mass,
    [property: JsonPropertyName("P1_Phase")] decimal? P1Phase,
    [property: JsonPropertyName("P2_mass")] decimal? P2Mass,
    [property: JsonPropertyName("P2_Phase")] decimal? P2Phase,
    [property: JsonPropertyName("ST_mass")] decimal? StMass,
    [property: JsonPropertyName("ST_Phase")] decimal? StPhase,
    [property: JsonPropertyName("RPM_Ref")] decimal? RpmRef,
    [property: JsonPropertyName("RPM_Max")] decimal? RpmMax,
    [property: JsonPropertyName("RPM_Min")] decimal? RpmMin,
    [property: JsonPropertyName("Gav")] decimal? Gav = null,
    [property: JsonPropertyName("Ang")] decimal? Ang = null);

public sealed record FailurePayload(string? Code, string? Message, string? FailedStep);

public sealed record ProductionWarning(string Code, string Message, string PartNo,
    string MachinePartName, string MesPartName);

public sealed record ProductionResultAcceptedResponse(
    Guid EventId,
    bool Accepted,
    bool Duplicate,
    int AttemptNo,
    DateTimeOffset ReceivedAt,
    string Code = "ACCEPTED",
    string? WorkOrder = null,
    string? PartNo = null,
    int? PassQty = null,
    int? TargetQty = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProductionWarning[]? Warnings = null);

public sealed record BatchProductionResultRequest(
    [Required, MinLength(1), MaxLength(500)] IReadOnlyList<ProductionResultRequest> Items);

public sealed record BatchProductionResultItemResponse(
    int ItemIndex,
    Guid EventId,
    bool Accepted,
    bool Duplicate,
    int? AttemptNo,
    DateTimeOffset? ReceivedAt,
    int Status,
    bool Retryable,
    string? Error,
    string? Code = null,
    string? WorkOrder = null,
    string? PartNo = null,
    int? PassQty = null,
    int? TargetQty = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProductionWarning[]? Warnings = null);
