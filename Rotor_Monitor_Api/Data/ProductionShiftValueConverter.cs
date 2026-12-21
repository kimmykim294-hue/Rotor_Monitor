using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace RotorMonitor.Api.Data;

public sealed class ProductionShiftValueConverter() : ValueConverter<string, short>(
    value => ToCode(value), value => FromCode(value))
{
    private static short ToCode(string value) => value switch
    {
        "UNASSIGNED" => 0, "DAY" => 1, "NIGHT" => 2,
        _ => throw new InvalidOperationException($"Unsupported production shift '{value}'.")
    };
    internal static string FromCode(short value) => value switch
    {
        0 => "UNASSIGNED", 1 => "DAY", 2 => "NIGHT",
        _ => throw new InvalidOperationException($"Unsupported production shift code '{value}'.")
    };
}
