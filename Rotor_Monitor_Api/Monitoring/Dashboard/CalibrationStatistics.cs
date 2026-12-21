using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Monitoring.Services;

// Preserve the existing endpoint contract while sharing the statistics query.
public static class CalibrationStatistics
{
    public static async Task<object?> ReadAsync(RotorMonitorDbContext db, TimeProvider clock,
        string machineId, int days, CancellationToken cancellationToken)
    {
        var data = await StatusStatistics.ReadAsync(db, clock, machineId, MachineStatus.Calculate, days, cancellationToken);
        return data is null ? null : new
        {
            machine = new
            {
                data.Machine.MachineId,
                data.Machine.MachineName,
                CalibrationRequestCount = data.LifetimeCount,
                LastCalibrationRequestedAt = data.LatestAt
            },
            from = data.From,
            to = data.To,
            bucket = data.Bucket,
            timeZone = data.TimeZone,
            total = data.Total,
            items = data.Items
        };
    }
}
