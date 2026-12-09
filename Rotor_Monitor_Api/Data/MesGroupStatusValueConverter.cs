using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace RotorMonitor.Api.Data;

public sealed class MesGroupStatusValueConverter() : ValueConverter<string, short>(
    value => ToCode(value), value => FromCode(value))
{
    private static short ToCode(string value) => value switch
    {
        "UNMAPPED" => 1,
        "ACTIVE" => 2,
        "IGNORED" => 3,
        _ => throw new InvalidOperationException($"Unsupported MES group status '{value}'.")
    };

    private static string FromCode(short value) => value switch
    {
        1 => "UNMAPPED",
        2 => "ACTIVE",
        3 => "IGNORED",
        _ => throw new InvalidOperationException($"Unsupported MES group status code '{value}'.")
    };
}
