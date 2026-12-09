using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace RotorMonitor.Api.Data;

/// <summary>Keeps the wire/domain values stable while PostgreSQL stores a compact code.</summary>
public sealed class ProductionResultValueConverter() : ValueConverter<string, short>(
    value => ToCode(value), value => FromCode(value))
{
    internal static short ToCode(string value) => value switch
    {
        "PASS" => 1,
        "FAIL" => 2,
        "NG" => 3,
        _ => throw new InvalidOperationException($"Production result must be PASS, FAIL or NG, but was '{value}'.")
    };

    private static string FromCode(short value) => value switch
    {
        1 => "PASS",
        2 => "FAIL",
        3 => "NG",
        _ => throw new InvalidOperationException($"Unsupported production result code '{value}'.")
    };
}
