using RotorMonitor.Api.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Monitoring.Services;

public static class MachineStatusDurations
{
    public static async Task<object> CachedPageAsync(RotorMonitorDbContext db, IMemoryCache cache,
        string process, int days, int page, string view, TimeProvider clock, CancellationToken ct)
    {
        var key=$"duration:{clock.GetUtcNow().ToOffset(TimeSpan.FromHours(7)):yyyy-MM-dd}:{process}:{days}:{page}:{view}";
        if(cache.TryGetValue(key,out object? hit)&&hit is not null)return hit;
        var gate=BoundedKeyedLock.ForCache(key);
        await gate.WaitAsync(ct);
        try {
            if(cache.TryGetValue(key,out hit)&&hit is not null)return hit;
            var result=await PageAsync(db,process,days,page,view,clock.GetUtcNow(),ct);
            // Bound cached page keys to plausible directory pages.
            if(page<=100)cache.Set(key,result,TimeSpan.FromSeconds(15));
            return result;
        } finally {gate.Release();}
    }
    public sealed record PageRow(string MachineId, string Name, DateTimeOffset? LastHeartbeatAt,
        double Online, double Idle, double Alarm, double Maintenance, double Calculate, double ExplicitOffline,
        double Known, double Away, long Total);

    public static async Task<object> PageAsync(RotorMonitorDbContext db, string process, int days,
        int page, string view, DateTimeOffset now, CancellationToken ct)
    {
        var from = new DateTimeOffset(now.ToOffset(TimeSpan.FromHours(7)).Date, TimeSpan.FromHours(7))
            .AddDays(1 - days).ToUniversalTime();
        var processCode = ProductionProcessValueConverter.ToCode(process);
        var rows = await db.Database.SqlQuery<PageRow>($"""
            WITH selected AS MATERIALIZED (
                SELECT m.* FROM machines m LEFT JOIN machine_states st ON st."MachineRefId"=m."Id"
                WHERE m."ProcessType"={processCode}
                ORDER BY CASE WHEN {view}='name' THEN m."MachineName" END,
                    CASE WHEN {view}='latest' THEN st."LastHeartbeatAt" END DESC NULLS LAST,m."MachineId"
                LIMIT CASE WHEN {view} IN ('name','latest') THEN 5 ELSE 2147483647 END
                OFFSET CASE WHEN {view} IN ('name','latest') THEN {(page-1)*5} ELSE 0 END
            ), process_events AS (
                SELECT c.*, m."MachineId" FROM machine_process_changes c
                JOIN selected m ON m."Id"=c."MachineRefId"
                WHERE c."ChangedAt">={from} AND c."ChangedAt"<{now}
                    AND c."MachineRefId" IN (SELECT "Id" FROM selected)
                UNION ALL
                SELECT c.*, m."MachineId" FROM selected m CROSS JOIN LATERAL (
                    SELECT h.* FROM machine_process_changes h WHERE h."MachineRefId"=m."Id" AND h."ChangedAt"<{from}
                    ORDER BY h."ChangedAt" DESC,h."Id" DESC LIMIT 1
                ) c
            ), process_periods AS (
                SELECT "MachineId", "ProcessType", "ChangedAt",
                    LEAD("ChangedAt",1,{now}) OVER(PARTITION BY "MachineId" ORDER BY "ChangedAt","Id") AS "Until"
                FROM process_events
            ), durations AS (
                SELECT m."MachineId", m."MachineName" AS "Name", st."LastHeartbeatAt",
                    COALESCE(SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {now}) - GREATEST(s."StartAt", {from})))) FILTER (WHERE s."Status" = 1),0)::float8 AS "Online",
                    COALESCE(SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {now}) - GREATEST(s."StartAt", {from})))) FILTER (WHERE s."Status" = 3),0)::float8 AS "Idle",
                    COALESCE(SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {now}) - GREATEST(s."StartAt", {from})))) FILTER (WHERE s."Status" = 6),0)::float8 AS "Alarm",
                    COALESCE(SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {now}) - GREATEST(s."StartAt", {from})))) FILTER (WHERE s."Status" = 4),0)::float8 AS "Maintenance",
                    COALESCE(SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {now}) - GREATEST(s."StartAt", {from})))) FILTER (WHERE s."Status" = 5),0)::float8 AS "Calculate",
                    COALESCE(SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {now}) - GREATEST(s."StartAt", {from})))) FILTER (WHERE s."Status" = 2),0)::float8 AS "ExplicitOffline",
                    COALESCE(GREATEST(0,EXTRACT(EPOCH FROM ({now} - GREATEST({from},
                        COALESCE((SELECT MIN(h."StartAt") FROM machine_status_spans h WHERE h."MachineRefId"=m."Id" AND h."ProcessType"={processCode}), {now}))))),0)::float8 AS "Known"
                FROM selected m LEFT JOIN machine_states st ON st."MachineRefId"=m."Id"
                LEFT JOIN machine_status_spans s ON s."MachineRefId"=m."Id" AND s."ProcessType"={processCode}
                    AND s."StartAt" < {now} AND s."EndAt" > {from}
                WHERE m."ProcessType"={processCode}
                GROUP BY m."Id",m."MachineId",m."MachineName",st."LastHeartbeatAt"
            )
            , measured AS (
                SELECT d.*, COALESCE((SELECT SUM(GREATEST(0, EXTRACT(EPOCH FROM
                    (LEAST(p."Until",{now}) - GREATEST(p."ChangedAt", {now} - d."Known" * INTERVAL '1 second')))))
                    FROM process_periods p WHERE p."MachineId"=d."MachineId" AND p."ProcessType"<>{processCode}),0)::float8 AS "Away"
                FROM durations d
            ), scoped AS (
                SELECT "MachineId","Name","LastHeartbeatAt","Online","Idle","Alarm","Maintenance","Calculate","ExplicitOffline",
                    GREATEST(0,"Known"-"Away") AS "Known", "Away" FROM measured
            )
            SELECT *, (SELECT COUNT(*) FROM machines WHERE "ProcessType"={processCode}) AS "Total" FROM scoped
            ORDER BY
                CASE WHEN {view}='name' THEN "Name" END ASC,
                CASE WHEN {view}='latest' THEN "LastHeartbeatAt" END DESC NULLS LAST,
                CASE WHEN {view}='availability' THEN "Online"/NULLIF("Known",0) END ASC NULLS LAST,
                CASE WHEN {view}='attention' THEN "Known"-"Online"-"Idle"-"Calculate" END DESC,
                "MachineId"
            LIMIT 5 OFFSET CASE WHEN {view} IN ('name','latest') THEN 0 ELSE {(page - 1) * 5} END
            """).ToListAsync(ct);
        return new { from, to = now, page, pageSize = 5, total = rows.FirstOrDefault()?.Total ??
            await db.Machines.CountAsync(m => m.ProcessType == process, ct), items = rows.Select(r => new {
                id = r.MachineId, name = r.Name, lastHeartbeatAt = r.LastHeartbeatAt,
                knownSeconds = r.Known, values = new Dictionary<string,double> {
                    ["RUN"]=r.Online,["STANDBY"]=r.Idle,["ERROR"]=r.Alarm,["MAINTENANCE"]=r.Maintenance,
                    ["CALCULATE"]=r.Calculate,["OFFLINE"]=Math.Max(0,r.Known-r.Online-r.Idle-r.Alarm-r.Maintenance-r.Calculate),
                    ["UNKNOWN"]=Math.Max(0,(now-from).TotalSeconds-r.Known-r.Away),
                    ["NOT_ASSIGNED"]=r.Away
                }, availability = r.Known > 0 ? (double?)(r.Online/r.Known) : null
            }) };
    }
    public sealed record DurationRow(string MachineId, short StatusCode, double Seconds);

    // Called under the heartbeat's per-machine advisory lock and transaction.
    public static async Task TrackAsync(RotorMonitorDbContext db, string machineId, string process,
        string status, DateTimeOffset now, CancellationToken ct)
    {
        var statusCode = MachineStatusValueConverter.ToCode(status);
        var processCode = ProductionProcessValueConverter.ToCode(process);
        var machineRefId = await db.Machines.Where(x => x.MachineId == machineId)
            .Select(x => x.Id).SingleAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE machine_status_spans SET "EndAt" = {now}
            WHERE "MachineRefId" = {machineRefId} AND "EndAt" > {now}
              AND ("ProcessType" <> {processCode} OR "Status" <> {statusCode});
            INSERT INTO machine_status_spans ("MachineRefId", "ProcessType", "Status", "StartAt", "EndAt")
            SELECT {machineRefId}, {processCode}, {statusCode}, {now}, {now.AddMinutes(2)}
            WHERE NOT EXISTS (SELECT 1 FROM machine_status_spans
                WHERE "MachineRefId" = {machineRefId} AND "ProcessType" = {processCode}
                  AND "Status" = {statusCode} AND "EndAt" >= {now});
            UPDATE machine_status_spans SET "EndAt" = {now.AddMinutes(2)}
            WHERE "MachineRefId" = {machineRefId} AND "ProcessType" = {processCode}
              AND "Status" = {statusCode} AND "EndAt" >= {now};
            """, ct);
    }

    public static async Task<object> ReadAsync(RotorMonitorDbContext db, string process,
        DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        // Only status spans are read; production results never participate.
        var processCode = ProductionProcessValueConverter.ToCode(process);
        var rows = await db.Database.SqlQuery<DurationRow>($"""
            SELECT m."MachineId", s."Status" AS "StatusCode",
                SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {to}) - GREATEST(s."StartAt", {from}))))::double precision AS "Seconds"
            FROM machine_status_spans s JOIN machines m ON m."Id" = s."MachineRefId"
            WHERE s."ProcessType" = {processCode} AND s."StartAt" < {to} AND s."EndAt" > {from}
            GROUP BY m."MachineId", s."Status"
            """).ToListAsync(ct);
        var starts = await db.Database.SqlQuery<TrackingStart>($"""
            SELECT m."MachineId", MIN(s."StartAt") AS "StartedAt"
            FROM machine_status_spans s JOIN machines m ON m."Id" = s."MachineRefId"
            WHERE s."ProcessType" = {processCode} GROUP BY m."MachineId"
            """).ToListAsync(ct);
        return new { from, to, items = starts.Select(start => new
        {
            machineId = start.MachineId,
            durations = rows.Where(r => r.MachineId == start.MachineId)
                .Select(r => new { status = MachineStatusValueConverter.FromCode(r.StatusCode), seconds = r.Seconds }).ToList(),
            knownSeconds = Math.Max(0, (to - (start.StartedAt > from ? start.StartedAt : from)).TotalSeconds)
        }) };
    }

    public sealed record TrackingStart(string MachineId, DateTimeOffset StartedAt);
}
