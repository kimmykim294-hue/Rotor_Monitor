using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Monitoring.Services;

public static class StatusStatistics
{
    public sealed record Bucket(DateTimeOffset BucketStart, long Count);
    public sealed record MachineInfo(string MachineId, string MachineName);
    public sealed record Response(MachineInfo Machine, string Status, long LifetimeCount,
        DateTimeOffset? LatestAt, DateTimeOffset From, DateTimeOffset To, string Bucket,
        string TimeZone, long Total, IReadOnlyList<Bucket> Items);

    public static bool IsTracked(string status) =>
        status is MachineStatus.Calculate or MachineStatus.Error or MachineStatus.Maintenance;

    public static async Task<Response?> ReadAsync(RotorMonitorDbContext db, TimeProvider clock,
        string machineId, string status, int days, CancellationToken cancellationToken, string? processType = null)
    {
        if (days is not (1 or 7 or 30)) throw new ArgumentOutOfRangeException(nameof(days));
        if (!MachineStatus.TryNormalize(status, out status) || !IsTracked(status))
            throw new ArgumentException("Unsupported statistics status.", nameof(status));
        await using var transaction = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        var machine = await db.Machines.AsNoTracking().Where(x => x.MachineId == machineId)
            .Select(x => new
            {
                x.MachineId,
                x.Id,
                x.MachineName,
                LifetimeCount = status == MachineStatus.Calculate ? x.CalibrationRequestCount :
                    status == MachineStatus.Error ? x.AlarmCount : x.MaintenanceCount,
                LatestAt = status == MachineStatus.Calculate ? x.LastCalibrationRequestedAt :
                    status == MachineStatus.Error ? x.LastAlarmAt : x.LastMaintenanceAt
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (machine is null) return null;
        var selectedProcess = ProductionProcesses.Normalize(processType);
        var profile = processType is null ? null : await db.MachineProcessStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.MachineRefId == machine.Id && x.ProcessType == selectedProcess, cancellationToken);
        var lifetimeCount = processType is null ? machine.LifetimeCount : status == MachineStatus.Calculate
            ? profile?.CalibrationRequestCount ?? 0 : status == MachineStatus.Error ? profile?.AlarmCount ?? 0 : profile?.MaintenanceCount ?? 0;
        var latestAt = processType is null ? machine.LatestAt : status == MachineStatus.Calculate
            ? profile?.LastCalibrationRequestedAt : status == MachineStatus.Error ? profile?.LastAlarmAt : profile?.LastMaintenanceAt;
        var to = clock.GetUtcNow();
        var midnight = new DateTimeOffset(to.ToOffset(TimeSpan.FromHours(7)).Date, TimeSpan.FromHours(7));
        var from = midnight.AddDays(1 - days).ToUniversalTime();
        var bucket = days == 1 ? "hour" : "day";
        var statusCode = MachineStatusValueConverter.ToCode(status);
        var processCode = ProductionProcessValueConverter.ToCode(selectedProcess);
        var rows = await db.Database.SqlQuery<Bucket>($"""
            SELECT date_trunc({bucket}, "OccurredAt" AT TIME ZONE 'Asia/Bangkok') AT TIME ZONE 'Asia/Bangkok' AS "BucketStart",
                   count(*) AS "Count"
            FROM machine_status_events
            WHERE "MachineRefId" = {machine.Id} AND "Status" = {statusCode}
                AND ({processType == null} OR "ProcessType" = {processCode})
                AND "OccurredAt" >= {from} AND "OccurredAt" < {to}
            GROUP BY 1 ORDER BY 1
            """).ToListAsync(cancellationToken);
        var counts = rows.ToDictionary(x => x.BucketStart, x => x.Count);
        var items = new List<Bucket>();
        for (var at = from; at < to; at = days == 1 ? at.AddHours(1) : at.AddDays(1))
            items.Add(new Bucket(at, counts.GetValueOrDefault(at)));
        await transaction.CommitAsync(cancellationToken);
        return new(new(machine.MachineId, machine.MachineName), status, lifetimeCount,
            latestAt, from, to, bucket, "Asia/Bangkok", rows.Sum(x => x.Count), items);
    }
}
