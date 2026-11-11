using System.ComponentModel.DataAnnotations;

namespace RotorMonitor.Api.Contracts;

public sealed record UpsertWorkOrderRequest(
    [Required, MaxLength(100)] string WorkOrder,
    [Required, MaxLength(150)] string Model,
    [Range(1, int.MaxValue)] int TargetQty);

public sealed record CompleteWorkOrderProcessRequest(
    [Required, MaxLength(50)] string ProcessType,
    [Required, MaxLength(100)] string OperationCode,
    DateTimeOffset ExpectedUpdatedAt,
    [Required, MinLength(8), MaxLength(1000)] string Note);

public sealed record HeartbeatRequest(
    [Required, MaxLength(100)] string MachineId,
    [Required, MaxLength(50)] string MacAddress,
    [Required] string Status,
    [MaxLength(1000)] string? Message = null,
    [MaxLength(50)] string? ProcessType = null,
    [MaxLength(100)] string? DeviceName = null);
