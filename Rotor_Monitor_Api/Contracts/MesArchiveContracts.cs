using System.Text.Json;
using System.Text.Json.Serialization;

namespace RotorMonitor.Api.Contracts;

public sealed record MesLoginRequest(string Username, string Password);

public sealed record MesArchiveSearchRequest(
    string GroupName,
    string LineName,
    DateTimeOffset From,
    DateTimeOffset To,
    int Page = 1,
    int PageSize = 20,
    string? Search = null);

public sealed class MesSession
{
    [JsonPropertyName("id")] public string Id { get; init; } = "";
    [JsonPropertyName("employeeId")] public string EmployeeId { get; init; } = "";
    [JsonPropertyName("sessionText")] public string SessionText { get; init; } = "";
    [JsonPropertyName("token")] public string Token { get; init; } = "";
    [JsonPropertyName("schema")] public string Schema { get; init; } = "";
    [JsonPropertyName("plant")] public string Plant { get; init; } = "";
    [JsonPropertyName("createdAt")] public DateTimeOffset CreatedAt { get; init; }
    [JsonPropertyName("updatedAt")] public DateTimeOffset UpdatedAt { get; init; }
    [JsonPropertyName("expiresAt")] public DateTimeOffset ExpiresAt { get; init; }
    [JsonPropertyName("isActive")] public bool IsActive { get; init; }
}

public sealed class MesTestDataEnvelope
{
    [JsonPropertyName("success")] public bool Success { get; init; }
    [JsonPropertyName("message")] public string? Message { get; init; }
    [JsonPropertyName("data")] public List<MesTestDataRow> Data { get; init; } = [];
}

public sealed class MesTestDataRow
{
    [JsonPropertyName("PART_NO")] public string? PartNo { get; init; }
    [JsonPropertyName("SERIAL_NUMBER")] public string? SerialNumber { get; init; }
    [JsonPropertyName("GROUP_NAME")] public string? GroupName { get; init; }
    [JsonPropertyName("STATION_NAME")] public string? StationName { get; init; }
    [JsonPropertyName("MO_NUMBER")] public string? WorkOrder { get; init; }
    [JsonPropertyName("MODEL_NAME")] public string? ModelName { get; init; }
    [JsonPropertyName("MODEL_DESC")] public string? ModelDescription { get; init; }
    [JsonPropertyName("LINE_NAME")] public string? LineName { get; init; }
    [JsonPropertyName("RESULT")] public string? Result { get; init; }
    [JsonPropertyName("TEST_DATE")] public string? TestDate { get; init; }
    [JsonPropertyName("TEST_ITEM_FILE_PATH")] public string? TestItemFilePath { get; init; }
    [JsonPropertyName("LOG_ID")] public string? LogId { get; init; }
    [JsonPropertyName("LOG_DATA_FILE_PATH")] public string? LogDataFilePath { get; init; }
    [JsonPropertyName("EMP_NO")] public string? EmployeeNumber { get; init; }
    [JsonPropertyName("EQUIPMENTS_ID")] public string? EquipmentId { get; init; }
    [JsonPropertyName("SUB_PROGRAM")] public string? SubProgram { get; init; }
    [JsonPropertyName("SUB_PROGRAM_VERSION")] public string? SubProgramVersion { get; init; }
    [JsonPropertyName("TEST_DATA")] public JsonElement? TestData { get; init; }
}
