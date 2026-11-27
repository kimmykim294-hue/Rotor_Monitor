using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Services;

public sealed class ProductionHourlySummaryService(
    RotorMonitorDbContext db,
    IOptions<TimeOptions> timeOptions)
{
    private readonly TimeZoneInfo _plantTimeZone = ResolveTimeZone(timeOptions.Value.PlantTimeZoneId);

    public Task RecordAttemptAsync(
        DateTimeOffset resultAt,
        string machineId,
        string workOrder,
        string processType,
        string operationCode,
        string result,
        decimal? cycleTimeSeconds,
        decimal? rpm,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        var bucketStart = GetBucketStart(resultAt);
        var pass = result == "PASS" ? 1 : 0;
        var fail = result == "FAIL" ? 1 : 0;
        var ng = result == "NG" ? 1 : 0;
        // Keep invalid source values on the raw event for diagnostics, but never let
        // null/negative durations contaminate operational cycle-time aggregates.
        var validCycleTime = cycleTimeSeconds is >= 0 ? cycleTimeSeconds : null;
        var cycleTotal = validCycleTime ?? 0;
        var cycleSamples = validCycleTime.HasValue ? 1 : 0;
        var rpmTotal = rpm ?? 0;
        var rpmSamples = rpm.HasValue ? 1 : 0;
        var processCode = ProductionProcessValueConverter.ToCode(processType);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO production_hourly_summaries
                ("BucketStart", "MachineRefId", "WorkOrderRefId", "ProcessType", "OperationCode", "PassAttempts", "FailAttempts", "TestFailAttempts",
                 "Output", "CycleTimeTotalSeconds", "CycleTimeSamples", "RpmTotal", "RpmSamples", "UpdatedAt")
            VALUES ({bucketStart}, (SELECT "Id" FROM machines WHERE "MachineId"={machineId}),
                    (SELECT "Id" FROM work_orders WHERE "WorkOrderNumber"={workOrder}),
                    {processCode}, {operationCode}, {pass}, {fail}, {ng}, 0,
                    {cycleTotal}, {cycleSamples}, {rpmTotal}, {rpmSamples}, {updatedAt})
            ON CONFLICT ("BucketStart", "MachineRefId", "WorkOrderRefId", "ProcessType", "OperationCode") DO UPDATE SET
                "PassAttempts" = production_hourly_summaries."PassAttempts" + EXCLUDED."PassAttempts",
                "FailAttempts" = production_hourly_summaries."FailAttempts" + EXCLUDED."FailAttempts",
                "TestFailAttempts" = production_hourly_summaries."TestFailAttempts" + EXCLUDED."TestFailAttempts",
                "CycleTimeTotalSeconds" = production_hourly_summaries."CycleTimeTotalSeconds" + EXCLUDED."CycleTimeTotalSeconds",
                "CycleTimeSamples" = production_hourly_summaries."CycleTimeSamples" + EXCLUDED."CycleTimeSamples",
                "RpmTotal" = production_hourly_summaries."RpmTotal" + EXCLUDED."RpmTotal",
                "RpmSamples" = production_hourly_summaries."RpmSamples" + EXCLUDED."RpmSamples",
                "UpdatedAt" = EXCLUDED."UpdatedAt";
            """, cancellationToken);
    }

    public Task AdjustOutputAsync(
        DateTimeOffset resultAt,
        string machineId,
        string workOrder,
        string processType,
        string operationCode,
        int delta,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        var bucketStart = GetBucketStart(resultAt);
        var processCode = ProductionProcessValueConverter.ToCode(processType);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO production_hourly_summaries
                ("BucketStart", "MachineRefId", "WorkOrderRefId", "ProcessType", "OperationCode", "PassAttempts", "FailAttempts", "TestFailAttempts",
                 "Output", "CycleTimeTotalSeconds", "CycleTimeSamples", "RpmTotal", "RpmSamples", "UpdatedAt")
            VALUES ({bucketStart}, (SELECT "Id" FROM machines WHERE "MachineId"={machineId}),
                    (SELECT "Id" FROM work_orders WHERE "WorkOrderNumber"={workOrder}),
                    {processCode}, {operationCode}, 0, 0, 0, GREATEST(0, {delta}), 0, 0, 0, 0, {updatedAt})
            ON CONFLICT ("BucketStart", "MachineRefId", "WorkOrderRefId", "ProcessType", "OperationCode") DO UPDATE SET
                "Output" = GREATEST(0, production_hourly_summaries."Output" + {delta}),
                "UpdatedAt" = EXCLUDED."UpdatedAt";
            """, cancellationToken);
    }

    private DateTimeOffset GetBucketStart(DateTimeOffset value)
    {
        var local = TimeZoneInfo.ConvertTime(value, _plantTimeZone);
        var localHour = new DateTimeOffset(
            local.Year, local.Month, local.Day, local.Hour, 0, 0, local.Offset);
        return localHour.ToUniversalTime();
    }

    private static TimeZoneInfo ResolveTimeZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time"); }
    }
}
