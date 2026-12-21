using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Production.Services;

public sealed class OperatorHourlySummaryService(
    RotorMonitorDbContext db,
    IOptions<TimeOptions> timeOptions)
{
    public const string UnassignedOperator = "UNASSIGNED";
    private readonly TimeZoneInfo _plantTimeZone = ResolveTimeZone(timeOptions.Value.PlantTimeZoneId);

    public Task RecordAttemptAsync(DateTimeOffset resultAt, string? operatorId, long machineRefId,
        long workOrderRefId, string processType, string result, decimal? cycleTimeSeconds,
        DateTimeOffset updatedAt, CancellationToken token)
    {
        var bucket = GetBucketStart(resultAt);
        var normalizedOperator = NormalizeOperator(operatorId);
        var pass = result == "PASS" ? 1 : 0;
        var materialFail = result == "FAIL" ? 1 : 0;
        var testFail = result == "NG" ? 1 : 0;
        var validCycle = cycleTimeSeconds is >= 0 ? cycleTimeSeconds.Value : 0;
        var cycleSamples = cycleTimeSeconds is >= 0 ? 1 : 0;
        var processCode = ProductionProcessValueConverter.ToCode(processType);

        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO operator_hourly_summaries
                ("BucketStart","OperatorId","MachineRefId","WorkOrderRefId","ProcessType",
                 "PassAttempts","MaterialFailAttempts","TestFailAttempts","Output",
                 "CycleTimeTotalSeconds","CycleTimeSamples","UpdatedAt")
            VALUES ({bucket},{normalizedOperator},{machineRefId},{workOrderRefId},{processCode},
                    {pass},{materialFail},{testFail},0,{validCycle},{cycleSamples},{updatedAt})
            ON CONFLICT ("BucketStart","OperatorId","MachineRefId","WorkOrderRefId","ProcessType")
            DO UPDATE SET
                "PassAttempts"=operator_hourly_summaries."PassAttempts"+EXCLUDED."PassAttempts",
                "MaterialFailAttempts"=operator_hourly_summaries."MaterialFailAttempts"+EXCLUDED."MaterialFailAttempts",
                "TestFailAttempts"=operator_hourly_summaries."TestFailAttempts"+EXCLUDED."TestFailAttempts",
                "CycleTimeTotalSeconds"=operator_hourly_summaries."CycleTimeTotalSeconds"+EXCLUDED."CycleTimeTotalSeconds",
                "CycleTimeSamples"=operator_hourly_summaries."CycleTimeSamples"+EXCLUDED."CycleTimeSamples",
                "UpdatedAt"=GREATEST(operator_hourly_summaries."UpdatedAt",EXCLUDED."UpdatedAt");
            """, token);
    }

    public Task AdjustOutputAsync(DateTimeOffset resultAt, string? operatorId, long machineRefId,
        long workOrderRefId, string processType, int delta, DateTimeOffset updatedAt,
        CancellationToken token)
    {
        var bucket = GetBucketStart(resultAt);
        var normalizedOperator = NormalizeOperator(operatorId);
        var processCode = ProductionProcessValueConverter.ToCode(processType);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO operator_hourly_summaries
                ("BucketStart","OperatorId","MachineRefId","WorkOrderRefId","ProcessType",
                 "PassAttempts","MaterialFailAttempts","TestFailAttempts","Output",
                 "CycleTimeTotalSeconds","CycleTimeSamples","UpdatedAt")
            VALUES ({bucket},{normalizedOperator},{machineRefId},{workOrderRefId},{processCode},
                    0,0,0,GREATEST(0,{delta}),0,0,{updatedAt})
            ON CONFLICT ("BucketStart","OperatorId","MachineRefId","WorkOrderRefId","ProcessType")
            DO UPDATE SET
                "Output"=GREATEST(0,operator_hourly_summaries."Output"+{delta}),
                "UpdatedAt"=GREATEST(operator_hourly_summaries."UpdatedAt",EXCLUDED."UpdatedAt");
            """, token);
    }

    public DateTimeOffset GetBucketStart(DateTimeOffset value)
    {
        var local = TimeZoneInfo.ConvertTime(value, _plantTimeZone);
        return new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 0, 0, local.Offset)
            .ToUniversalTime();
    }

    public static string NormalizeOperator(string? value) =>
        string.IsNullOrWhiteSpace(value) ? UnassignedOperator : value.Trim().ToUpperInvariant();

    private static TimeZoneInfo ResolveTimeZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time"); }
    }
}
