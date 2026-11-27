using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace RotorMonitor.Api.Data;

public sealed class ResultDispositionValueConverter() : ValueConverter<string, short>(
    value => ToCode(value), value => FromCode(value))
{
    private static short ToCode(string value) => value switch
    {
        "PRODUCTION" => 1,
        "WO_OR_LINE_REJECTED" => 2,
        "ARCHIVED_LATE" => 3,
        _ => throw new InvalidOperationException($"Unsupported result disposition '{value}'.")
    };
    private static string FromCode(short value) => value switch
    {
        1 => "PRODUCTION", 2 => "WO_OR_LINE_REJECTED", 3 => "ARCHIVED_LATE",
        _ => throw new InvalidOperationException($"Unsupported result disposition code '{value}'.")
    };
}
