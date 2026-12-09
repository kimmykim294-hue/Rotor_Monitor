using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace RotorMonitor.Api.Data;

public sealed class ModelProfileStatusValueConverter() : ValueConverter<string, short>(
    value => ToCode(value), value => FromCode(value))
{
    private static short ToCode(string value) => value switch
    {
        "DRAFT" => 1, "INCOMPLETE" => 2, "CONFIRMED" => 3, "INACTIVE" => 4,
        _ => throw new InvalidOperationException($"Unsupported profile status '{value}'.")
    };

    private static string FromCode(short value) => value switch
    {
        1 => "DRAFT", 2 => "INCOMPLETE", 3 => "CONFIRMED", 4 => "INACTIVE",
        _ => throw new InvalidOperationException($"Unsupported profile status code '{value}'.")
    };
}

public sealed class ModelProfileSourceValueConverter() : ValueConverter<string, short>(
    value => ToCode(value), value => FromCode(value))
{
    private static short ToCode(string value) => value switch
    {
        "MANUAL" => 1, "MES_HISTORY" => 2,
        _ => throw new InvalidOperationException($"Unsupported profile source '{value}'.")
    };

    private static string FromCode(short value) => value switch
    {
        1 => "MANUAL", 2 => "MES_HISTORY",
        _ => throw new InvalidOperationException($"Unsupported profile source code '{value}'.")
    };
}
