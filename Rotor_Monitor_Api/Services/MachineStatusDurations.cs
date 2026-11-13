using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Services;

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
        var rows = await db.Database.SqlQuery<PageRow>($"""
            WITH selected AS MATERIALIZED (
                SELECT m.* FROM machines m LEFT JOIN machine_states st ON st."MachineId"=m."MachineId"
                WHERE m."ProcessType"={process}
                ORDER BY CASE WHEN {view}='name' THEN m."MachineName" END,
                    CASE WHEN {view}='latest' THEN st."LastHeartbeatAt" END DESC NULLS LAST,m."MachineId"
                LIMIT CASE WHEN {view} IN ('name','latest') THEN 5 ELSE 2147483647 END
                OFFSET CASE WHEN {view} IN ('name','latest') THEN {(page-1)*5} ELSE 0 END
            ), process_events AS (
                SELECT c.* FROM machine_process_changes c
                WHERE c."ChangedAt">={from} AND c."ChangedAt"<{now}
                    AND c."MachineId" IN (SELECT "MachineId" FROM selected)
                UNION ALL
                SELECT c.* FROM selected m CROSS JOIN LATERAL (
                    SELECT h.* FROM machine_process_changes h WHERE h."MachineId"=m."MachineId" AND h."ChangedAt"<{from}
                    ORDER BY h."ChangedAt" DESC,h."Id" DESC LIMIT 1
                ) c
            ), process_periods AS (
                SELECT "MachineId", "ProcessType", "ChangedAt",
                    LEAD("ChangedAt",1,{now}) OVER(PARTITION BY "MachineId" ORDER BY "ChangedAt","Id") AS "Until"
                FROM process_events
            ), durations AS (
                SELECT m."MachineId", m."MachineName" AS "Name", st."LastHeartbeatAt",
                    COALESCE(SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {now}) - GREATEST(s."StartAt", {from})))) FILTER (WHERE s."Status" = 'RUN'),0)::float8 AS "Online",
                    COALESCE(SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {now}) - GREATEST(s."StartAt", {from})))) FILTER (WHERE s."Status" = 'STANDBY'),0)::float8 AS "Idle",
                    COALESCE(SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {now}) - GREATEST(s."StartAt", {from})))) FILTER (WHERE s."Status" = 'ERROR'),0)::float8 AS "Alarm",
                    COALESCE(SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {now}) - GREATEST(s."StartAt", {from})))) FILTER (WHERE s."Status" = 'MAINTENANCE'),0)::float8 AS "Maintenance",
                    COALESCE(SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {now}) - GREATEST(s."StartAt", {from})))) FILTER (WHERE s."Status" = 'CALCULATE'),0)::float8 AS "Calculate",
                    COALESCE(SUM(EXTRACT(EPOCH FROM (LEAST(s."EndAt", {now}) - GREATEST(s."StartAt", {from})))) FILTER (WHERE s."Status" = 'OFFLINE'),0)::float8 AS "ExplicitOffline",
                    COALESCE(GREATEST(0,EXTRACT(EPOCH FROM ({now} - GREATEST({from},
                        COALESCE((SELECT MIN(h."StartAt") FROM machine_status_spans h WHERE h."MachineId"=m."MachineId" AND h."ProcessType"={process}), {now}))))),0)::float8 AS "Known"
                FROM selected m LEFT JOIN machine_states st ON st."MachineId"=m."MachineId"
                LEFT JOIN machine_status_spans s ON s."MachineId"=m."MachineId" AND s."ProcessType"={process}
                    AND s."StartAt" < {now} AND s."EndAt" > {from}
                WHERE m."ProcessType"={process}
                GROUP BY m."MachineId",m."MachineName",st."LastHeartbeatAt"
            )
            , measured AS (
                SELECT d.*, COALESCE((SELECT SUM(GREATEST(0, EXTRACT(EPOCH FROM
                    (LEAST(p."Until",{now}) - GREATEST(p."ChangedAt", {now} - d."Known" * INTERVAL '1 second')))))
                    FROM process_periods p WHERE p."MachineId"=d."MachineId" AND p."ProcessType"<>{process}),0)::float8 AS "Away"
                FROM durations d
            ), scoped AS (
                SELECT "MachineId","Name","LastHeartbeatAt","Online","Idle","Alarm","Maintenance","Calculate","ExplicitOffline",
                    GREATEST(0,"Known"-"Away") AS "Known", "Away" FROM measured
            )
            SELECT *, (SELECT COUNT(*) FROM machines WHERE "ProcessType"={process}) AS "Total" FROM scoped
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
    public sealed record DurationRow(string MachineId, string Status, double Seconds);

    // Called under the heartbeat's per-machine advisory lock and transaction.
    public static async Task TrackAsync(RotorMonitorDbContext db, string machineId, string process,
        string status, DateTimeOffset now, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE machine_status_spans SET "EndAt" = {now}
            WHERE "MachineId" = {machineId} AND "EndAt" > {now}
              AND ("ProcessType" <> {process} OR "Status" <> {status});
            INSERT INTO machine_status_spans ("MachineId", "ProcessType", "Status", "StartAt", "EndAt")
            SELECT {machineId}, {process}, {status}, {now}, {now.AddMinutes(2)}
            WHERE NOT EXISTS (SELECT 1 FROM machine_status_spans
                WHERE "MachineId" = {machineId} AND "ProcessType" = {process}
                  AND "Status" = {status} AND "EndAt" >= {now});
            UPDATE machine_status_spans SET "EndAt" = {now.AddMinutes(2)}
            WHERE "MachineId" = {machineId} AND "ProcessType" = {process}
              AND "Status" = {status} AND "EndAt" >= {now};
            """, ct);
    }

    public static async Task<object> ReadAsync(RotorMonitorDbContext db, string process,
        DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        // Only status spans are read; production results never participate.
        var rows = await db.Database.SqlQuery<DurationRow>($"""
            SELECT "MachineId", "Status",
                SUM(EXTRACT(EPOCH FROM (LEAST("EndAt", {to}) - GREATEST("StartAt", {from}))))::double precision AS "Seconds"
            FROM machine_status_spans
            WHERE "ProcessType" = {process} AND "StartAt" < {to} AND "EndAt" > {from}
            GROUP BY "MachineId", "Status"
            """).ToListAsync(ct);
        var starts = await db.Database.SqlQuery<TrackingStart>($"""
            SELECT "MachineId", MIN("StartAt") AS "StartedAt" FROM machine_status_spans
            WHERE "ProcessType" = {process} GROUP BY "MachineId"
            """).ToListAsync(ct);
        return new { from, to, items = starts.Select(start => new
        {
            machineId = start.MachineId,
            durations = rows.Where(r => r.MachineId == start.MachineId).ToList(),
            knownSeconds = Math.Max(0, (to - (start.StartedAt > from ? start.StartedAt : from)).TotalSeconds)
        }) };
    }

    public sealed record TrackingStart(string MachineId, DateTimeOffset StartedAt);
}
