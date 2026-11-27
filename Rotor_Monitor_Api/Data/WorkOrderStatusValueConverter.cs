using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace RotorMonitor.Api.Data;

public sealed class WorkOrderStatusValueConverter() : ValueConverter<string, short>(
    value => ToCode(value), value => FromCode(value))
{
    private static short ToCode(string value) => value switch
    {
        "ACTIVE" => 1,
        "COMPLETED" => 2,
        "ARCHIVED" => 3,
        _ => throw new InvalidOperationException($"Unsupported work-order status '{value}'.")
    };

    private static string FromCode(short value) => value switch
    {
        1 => "ACTIVE",
        2 => "COMPLETED",
        3 => "ARCHIVED",
        _ => throw new InvalidOperationException($"Unsupported work-order status code '{value}'.")
    };
}
