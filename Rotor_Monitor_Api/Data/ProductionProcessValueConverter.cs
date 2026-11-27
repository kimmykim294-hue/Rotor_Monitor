using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Data;

public sealed class ProductionProcessValueConverter() : ValueConverter<string, short>(
    value => ToCode(value),
    value => FromCode(value))
{
    public static short ToCode(string value) => ProductionProcesses.Normalize(value) switch
    {
        ProductionProcesses.ActiveBalance => 1,
        ProductionProcesses.AutoInsertMagnetRubber => 2,
        _ => throw new InvalidOperationException($"Unknown production process '{value}'.")
    };

    public static string FromCode(short value) => value switch
    {
        1 => ProductionProcesses.ActiveBalance,
        2 => ProductionProcesses.AutoInsertMagnetRubber,
        _ => throw new InvalidOperationException($"Unknown production process code '{value}'.")
    };
}
