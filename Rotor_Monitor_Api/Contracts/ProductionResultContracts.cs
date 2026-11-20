using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace RotorMonitor.Api.Contracts;

public sealed record ProductionResultRequest(
    [Required] Guid EventId,
    DateTimeOffset ResultAt,
    [Required] MachinePayload Machine,
    [Required] ProductionPayload Production,
    ProgramPayload? Program,
    [Required] ProductionResultPayload BalanceResult,
    TraceabilityPayload? Traceability,
    SourcePayload? Source,
    [MaxLength(50)] string? ProcessType = null,
    [MaxLength(100)] string? OperationCode = null,
    [Range(1, int.MaxValue)] int SchemaVersion = 1);

public sealed record MachinePayload(
    [Required, MaxLength(100)] string MachineId,
    [Required, MaxLength(150)] string MachineName,
    [MaxLength(100)] string? GroupName,
    [MaxLength(100)] string? LineName,
    [MaxLength(100)] string? StationName,
    [MaxLength(100)] string? OperatorId,
    [Required, MaxLength(50)] string MacAddress);

public sealed record ProductionPayload(
    [Required, MaxLength(100)] string WorkOrder,
    [Required, MaxLength(200)] string SerialNumber,
    [MaxLength(100)] string? PartNo,
    [MaxLength(300)] string? PartName);

public sealed record ProgramPayload(
    [MaxLength(100)] string? SubProgram,
    [MaxLength(100)] string? SubProgramVersion);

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
    [property: JsonPropertyName("Vib1")] decimal? Vib1,
    [property: JsonPropertyName("Vib_p1")] decimal? VibP1,
    [property: JsonPropertyName("Vib2")] decimal? Vib2,
    [property: JsonPropertyName("Vib_p2")] decimal? VibP2,
    [property: JsonPropertyName("RPM_Ref")] decimal? RpmRef,
    [property: JsonPropertyName("RPM_Max")] decimal? RpmMax,
    [property: JsonPropertyName("RPM_Min")] decimal? RpmMin);

public sealed record FailurePayload(string? Code, string? Message, string? FailedStep);

public sealed record TraceabilityPayload(
    string? ItemLogId,
    string? InlineCkbmId,
    string? KpidCkbmId,
    IReadOnlyList<string?>? JigIds,
    string? PointInspection);

public sealed record SourcePayload(
    string? SourceLogId,
    string? TestItemFilePath,
    string? LogDataFilePath);

public sealed record ProductionResultAcceptedResponse(
    Guid EventId,
    bool Accepted,
    bool Duplicate,
    int AttemptNo,
    DateTimeOffset ReceivedAt);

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
    string? Error);
