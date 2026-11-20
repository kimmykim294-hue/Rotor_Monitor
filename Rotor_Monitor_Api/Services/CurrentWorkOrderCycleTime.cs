using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Services;

public static class CurrentWorkOrderCycleTime
{
    public static async Task<Dictionary<string, decimal?>> ReadAsync(RotorMonitorDbContext db,
        IReadOnlyDictionary<string, string?> assignments, string processType, CancellationToken token)
    {
        var pairs = assignments.Where(x => !string.IsNullOrWhiteSpace(x.Value)).ToArray();
        if (pairs.Length == 0) return [];
        var ids = pairs.Select(x => x.Key).ToArray();
        var orders = pairs.Select(x => x.Value!).ToArray();
        // One page-scoped query, not one history query per card. No day restriction.
        var rows = await db.Database.SqlQuery<CycleRow>($"""
            WITH assignments AS (
                SELECT * FROM unnest({ids}::text[], {orders}::text[]) AS a(machine_id, work_order)
            ), samples AS (
            SELECT a.machine_id, SUM(e."CycleTimeSeconds") AS total, COUNT(e."CycleTimeSeconds") AS n
            FROM assignments a
            LEFT JOIN production_result_events e ON e."MachineId"=a.machine_id
                AND e."WorkOrder"=a.work_order AND e."ProcessType"={processType}
                AND e."Disposition"='PRODUCTION' AND e."CycleTimeSeconds">=0
            GROUP BY a.machine_id
            UNION ALL
            SELECT a.machine_id, SUM(d."CycleTimeTotalSeconds"), SUM(d."CycleTimeSamples")
            FROM assignments a JOIN production_daily_summaries d ON d."MachineId"=a.machine_id
                AND d."WorkOrder"=a.work_order AND d."ProcessType"={processType}
                AND d."CycleTimeTotalSeconds">=0 AND d."CycleTimeSamples">0
            GROUP BY a.machine_id
            )
            SELECT machine_id AS "MachineId", SUM(total)/NULLIF(SUM(n),0) AS "Average"
            FROM samples GROUP BY machine_id
            """).ToListAsync(token);
        return rows.ToDictionary(x => x.MachineId, x => x.Average);
    }

    private sealed class CycleRow
    {
        public string MachineId { get; init; } = "";
        public decimal? Average { get; init; }
    }
}
