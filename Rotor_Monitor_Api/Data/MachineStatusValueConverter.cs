using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Data;

public sealed class MachineStatusValueConverter() : ValueConverter<string, short>(
    value => ToCode(value), value => FromCode(value))
{
    public static short ToCode(string value)
    {
        if (!MachineStatus.TryNormalize(value, out var normalized))
            throw new InvalidOperationException($"Unsupported machine status '{value}'.");
        return normalized switch
        {
            MachineStatus.Run => 1, MachineStatus.Offline => 2, MachineStatus.Standby => 3,
            MachineStatus.Maintenance => 4, MachineStatus.Calculate => 5, MachineStatus.Error => 6,
            _ => throw new InvalidOperationException($"Unsupported machine status '{value}'.")
        };
    }
    public static string FromCode(short value) => value switch
    {
        1 => MachineStatus.Run, 2 => MachineStatus.Offline, 3 => MachineStatus.Standby,
        4 => MachineStatus.Maintenance, 5 => MachineStatus.Calculate, 6 => MachineStatus.Error,
        _ => throw new InvalidOperationException($"Unsupported machine status code '{value}'.")
    };
}
