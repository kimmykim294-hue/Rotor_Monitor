using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Services;

public sealed class MachinePeriodMetric {
    public string MachineId {get;init;}="";
    public int Total {get;init;}
    public int Pass {get;init;}
    public int Fail {get;init;}
    public int Output {get;init;}
    public decimal? AverageCycleTimeSeconds {get;init;}
    public decimal? AverageRpm {get;init;}
    public DateTimeOffset? LastResultAt {get;init;}
}

public static class MachinePeriodMetrics {
    // Whole plant-day windows ending now match the hourly/archive summaries.
    // Arbitrary historical sub-hour requests retain the exact raw-event path.
    public static bool CanUse(DateTimeOffset from,DateTimeOffset to,DateTimeOffset now,TimeSpan offset)=>
        from.ToOffset(offset).TimeOfDay==TimeSpan.Zero && Math.Abs((to-now).TotalSeconds)<60;

    public static async Task<Dictionary<string,MachinePeriodMetric>> ReadAsync(RotorMonitorDbContext db,
        string[] ids,string process,DateTimeOffset from,DateTimeOffset to,TimeSpan offset,CancellationToken ct) {
        var first=DateOnly.FromDateTime(from.ToOffset(offset).Date);
        var last=DateOnly.FromDateTime(to.ToOffset(offset).Date);
        var rows=await db.Database.SqlQuery<MachinePeriodMetric>($"""
            WITH source AS (
                SELECT "MachineId","PassAttempts","FailAttempts","Output","CycleTimeTotalSeconds","CycleTimeSamples","RpmTotal","RpmSamples"
                FROM production_hourly_summaries WHERE "MachineId"=ANY({ids}) AND "ProcessType"={process} AND "BucketStart">={from} AND "BucketStart"<={to}
                UNION ALL
                SELECT "MachineId","PassAttempts","FailAttempts","Output","CycleTimeTotalSeconds","CycleTimeSamples","RpmTotal","RpmSamples"
                FROM production_daily_summaries WHERE "MachineId"=ANY({ids}) AND "ProcessType"={process} AND "ProductionDate">={first} AND "ProductionDate"<={last}
            )
            SELECT s."MachineId",SUM("PassAttempts"+"FailAttempts")::int AS "Total",
                SUM("PassAttempts")::int AS "Pass",SUM("FailAttempts")::int AS "Fail",SUM("Output")::int AS "Output",
                SUM("CycleTimeTotalSeconds")/NULLIF(SUM("CycleTimeSamples"),0) AS "AverageCycleTimeSeconds",
                SUM("RpmTotal")/NULLIF(SUM("RpmSamples"),0) AS "AverageRpm",
                (SELECT e."ResultAt" FROM production_result_events e WHERE e."MachineId"=s."MachineId" AND e."ProcessType"={process}
                    AND e."Disposition"='PRODUCTION' AND e."ResultAt">={from} AND e."ResultAt"<={to}
                    ORDER BY e."ResultAt" DESC,e."Id" DESC LIMIT 1) AS "LastResultAt"
            FROM source s GROUP BY s."MachineId"
            """).ToListAsync(ct);
        return rows.ToDictionary(row=>row.MachineId);
    }
}
