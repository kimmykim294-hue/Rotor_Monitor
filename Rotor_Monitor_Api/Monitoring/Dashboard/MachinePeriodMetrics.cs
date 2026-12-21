using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed class MachinePeriodMetric {
    public string MachineId {get;init;}="";
    public int Total {get;init;}
    public int Pass {get;init;}
    public int Fail {get;init;}
    public int Ng {get;init;}
    public int Output {get;init;}
    public decimal? AverageCycleTimeSeconds {get;init;}
    public decimal? AverageRpm {get;init;}
    public DateTimeOffset? LastResultAt {get;init;}
}

public static class MachinePeriodMetrics {
    // Card list needs neither attempt counts nor the correlated raw-history lookup.
    public static async Task<Dictionary<string,MachinePeriodMetric>> ReadCardsAsync(RotorMonitorDbContext db,
        string[] ids,string process,DateTimeOffset from,DateTimeOffset to,TimeSpan offset,CancellationToken ct) {
        var first=DateOnly.FromDateTime(from.ToOffset(offset).Date);
        var last=DateOnly.FromDateTime(to.ToOffset(offset).Date);
        var processCode=ProductionProcessValueConverter.ToCode(process);
        var rows=await db.Database.SqlQuery<MachineCardMetric>($"""
            WITH source AS (
                SELECT m."MachineId",h."Output",h."CycleTimeTotalSeconds",h."CycleTimeSamples",h."RpmTotal",h."RpmSamples"
                FROM production_hourly_summaries h JOIN machines m ON m."Id"=h."MachineRefId"
                WHERE m."MachineId"=ANY({ids}) AND h."ProcessType"={processCode} AND h."BucketStart">={from} AND h."BucketStart"<={to}
                UNION ALL
                SELECT m."MachineId",d."Output",d."CycleTimeTotalSeconds",d."CycleTimeSamples",d."RpmTotal",d."RpmSamples"
                FROM production_daily_summaries d JOIN machines m ON m."Id"=d."MachineRefId"
                WHERE m."MachineId"=ANY({ids}) AND d."ProcessType"={processCode} AND d."ProductionDate">={first} AND d."ProductionDate"<={last}
            )
            SELECT "MachineId",SUM("Output")::int AS "Output",
                SUM("CycleTimeTotalSeconds")/NULLIF(SUM("CycleTimeSamples"),0) AS "AverageCycleTimeSeconds",
                CASE WHEN {process} = 'ACTIVE_BALANCE' THEN NULL
                  ELSE SUM("RpmTotal")/NULLIF(SUM("RpmSamples"),0) END AS "AverageRpm"
            FROM source GROUP BY "MachineId"
            """).ToListAsync(ct);
        return rows.ToDictionary(x=>x.MachineId,x=>new MachinePeriodMetric { MachineId=x.MachineId,
            Output=x.Output,AverageCycleTimeSeconds=x.AverageCycleTimeSeconds,AverageRpm=x.AverageRpm });
    }

    private sealed class MachineCardMetric {
        public string MachineId {get;init;}="";
        public int Output {get;init;}
        public decimal? AverageCycleTimeSeconds {get;init;}
        public decimal? AverageRpm {get;init;}
    }
    // Whole plant-day windows ending now match the hourly/archive summaries.
    // Arbitrary historical sub-hour requests retain the exact raw-event path.
    public static bool CanUse(DateTimeOffset from,DateTimeOffset to,DateTimeOffset now,TimeSpan offset)=>
        from.ToOffset(offset).TimeOfDay==TimeSpan.Zero && Math.Abs((to-now).TotalSeconds)<60;

    public static async Task<Dictionary<string,MachinePeriodMetric>> ReadAsync(RotorMonitorDbContext db,
        string[] ids,string process,DateTimeOffset from,DateTimeOffset to,TimeSpan offset,CancellationToken ct) {
        var first=DateOnly.FromDateTime(from.ToOffset(offset).Date);
        var last=DateOnly.FromDateTime(to.ToOffset(offset).Date);
        var processCode=ProductionProcessValueConverter.ToCode(process);
        var rows=await db.Database.SqlQuery<MachinePeriodMetric>($"""
            WITH source AS (
                SELECT m."MachineId",h."PassAttempts",h."FailAttempts",h."TestFailAttempts",h."Output",h."CycleTimeTotalSeconds",h."CycleTimeSamples",h."RpmTotal",h."RpmSamples"
                FROM production_hourly_summaries h JOIN machines m ON m."Id"=h."MachineRefId"
                WHERE m."MachineId"=ANY({ids}) AND h."ProcessType"={processCode} AND h."BucketStart">={from} AND h."BucketStart"<={to}
                UNION ALL
                SELECT m."MachineId",d."PassAttempts",d."FailAttempts",d."TestFailAttempts",d."Output",d."CycleTimeTotalSeconds",d."CycleTimeSamples",d."RpmTotal",d."RpmSamples"
                FROM production_daily_summaries d JOIN machines m ON m."Id"=d."MachineRefId"
                WHERE m."MachineId"=ANY({ids}) AND d."ProcessType"={processCode} AND d."ProductionDate">={first} AND d."ProductionDate"<={last}
            )
            SELECT s."MachineId",SUM("PassAttempts"+"FailAttempts"+"TestFailAttempts")::int AS "Total",
                SUM("PassAttempts")::int AS "Pass",SUM("FailAttempts")::int AS "Fail",
                SUM("TestFailAttempts")::int AS "Ng",SUM("Output")::int AS "Output",
                SUM("CycleTimeTotalSeconds")/NULLIF(SUM("CycleTimeSamples"),0) AS "AverageCycleTimeSeconds",
                SUM("RpmTotal")/NULLIF(SUM("RpmSamples"),0) AS "AverageRpm",
                (SELECT e."ResultAt" FROM production_result_events e
                 WHERE e."MachineRefId"=(SELECT m."Id" FROM machines m WHERE m."MachineId"=s."MachineId") AND e."ProcessType"={processCode}
                    AND e."Disposition"=1 AND e."ResultAt">={from} AND e."ResultAt"<={to}
                    ORDER BY e."ResultAt" DESC,e."Id" DESC LIMIT 1) AS "LastResultAt"
            FROM source s GROUP BY s."MachineId"
            """).ToListAsync(ct);
        return rows.ToDictionary(row=>row.MachineId);
    }
}
