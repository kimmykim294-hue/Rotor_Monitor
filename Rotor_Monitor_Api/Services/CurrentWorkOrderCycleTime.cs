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
        var processCode = ProductionProcessValueConverter.ToCode(processType);
        // One page-scoped query, not one history query per card. No day restriction.
        var rows = await db.Database.SqlQuery<CycleRow>($"""
            WITH assignments AS (
                SELECT a.*, m."Id" AS machine_ref_id, w."Id" AS work_order_ref_id
                FROM unnest({ids}::text[], {orders}::text[]) AS a(machine_id, work_order)
                JOIN machines m ON m."MachineId"=a.machine_id
                JOIN work_orders w ON w."WorkOrderNumber"=a.work_order
            ), samples AS (
            SELECT a.machine_id, SUM(e."CycleTimeSeconds") AS total, COUNT(e."CycleTimeSeconds") AS n
            FROM assignments a
            LEFT JOIN production_result_events e ON e."MachineRefId"=a.machine_ref_id
                AND e."WorkOrderRefId"=a.work_order_ref_id AND e."ProcessType"={processCode}
                AND e."Disposition"=1 AND e."CycleTimeSeconds">=0
            GROUP BY a.machine_id
            UNION ALL
            SELECT a.machine_id, SUM(d."CycleTimeTotalSeconds"), SUM(d."CycleTimeSamples")
            FROM assignments a
            JOIN machines m ON m."MachineId"=a.machine_id
            JOIN work_orders w ON w."WorkOrderNumber"=a.work_order
            JOIN production_daily_summaries d ON d."MachineRefId"=m."Id"
                AND d."WorkOrderRefId"=w."Id" AND d."ProcessType"={processCode}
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
