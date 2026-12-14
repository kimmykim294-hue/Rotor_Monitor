using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Services;

internal static class OperatorCycleTimes
{
    public sealed record Measurement(long? Id, long MachineRefId, double? ElapsedSeconds,
        double? ActiveSeconds, int EligibleSamples, int MeasuredSamples);

    public static Task<List<Measurement>> ReadAsync(RotorMonitorDbContext db, string machineId,
        long[] resultIds, string? processType, DateTimeOffset? from, DateTimeOffset? to,
        bool summarize, CancellationToken ct, string? workOrder = null) =>
        ReadAsync(db, [machineId], [workOrder], resultIds, processType, from, to, summarize, ct);

    public static Task<List<Measurement>> ReadWorkOrdersAsync(RotorMonitorDbContext db,
        IReadOnlyDictionary<string, string> assignments, string processType, CancellationToken ct)
    {
        if (assignments.Count == 0) return Task.FromResult(new List<Measurement>());
        var pairs = assignments.ToArray();
        return ReadAsync(db, pairs.Select(pair => pair.Key).ToArray(),
            pairs.Select(pair => pair.Value).ToArray(), [], processType,
            DateTimeOffset.MinValue, DateTimeOffset.MaxValue, true, ct);
    }

    private static Task<List<Measurement>> ReadAsync(RotorMonitorDbContext db, string[] machineIds,
        string?[] workOrders, long[] resultIds, string? processType, DateTimeOffset? from, DateTimeOffset? to,
        bool summarize, CancellationToken ct)
    {
        var process = ProductionProcessValueConverter.ToCode(processType ?? ProductionProcesses.ActiveBalance);
        var online = MachineStatusValueConverter.ToCode(MachineStatus.Run);
        // Page queries seek by result ID. Summaries are scoped to the requested machine assignments.
        return db.Database.SqlQuery<Measurement>($"""
            WITH candidates AS (
                SELECT r.* FROM production_result_events r
                WHERE NOT {summarize} AND r."Id" = ANY({resultIds})
                    AND r."Disposition" = 1 AND r."AttemptNo" = 1
                UNION ALL
                SELECT r.* FROM unnest({machineIds}::text[], {workOrders}::text[]) AS a(machine_id, work_order)
                JOIN machines m ON m."MachineId" = a.machine_id
                LEFT JOIN work_orders w ON w."WorkOrderNumber" = a.work_order
                JOIN production_result_events r ON r."MachineRefId" = m."Id"
                WHERE {summarize}
                    AND r."ProcessType" = {process} AND r."Disposition" = 1 AND r."AttemptNo" = 1
                    AND r."ResultAt" >= {from} AND r."ResultAt" <= {to}
                    AND (a.work_order IS NULL OR r."WorkOrderRefId" = w."Id")
            ), gaps AS (
                SELECT r."Id", r."MachineRefId", r."ProcessType", r."ResultAt", p."ResultAt" AS previous_at
                FROM candidates r
                CROSS JOIN LATERAL (
                    SELECT h."Id", h."ResultAt", h."WorkOrderRefId", h."PartNo", h."ProcessType", h."SerialNumber"
                    FROM production_result_events h
                    WHERE h."MachineRefId" = r."MachineRefId" AND h."Disposition" = 1 AND h."AttemptNo" = 1
                        AND (h."ResultAt", h."Id") < (r."ResultAt", r."Id")
                    ORDER BY h."ResultAt" DESC, h."Id" DESC LIMIT 1
                ) p
                WHERE r."WorkOrderRefId" = p."WorkOrderRefId" AND r."ProcessType" = p."ProcessType"
                    AND r."PartNo" IS NOT NULL AND r."PartNo" = p."PartNo"
                    AND r."SerialNumber" <> p."SerialNumber" AND r."ResultAt" > p."ResultAt"
                    AND NOT EXISTS (
                        SELECT 1 FROM production_result_events h
                        WHERE h."MachineRefId" = r."MachineRefId" AND h."Disposition" = 1
                            AND (h."ResultAt", h."Id") > (p."ResultAt", p."Id")
                            AND (h."ResultAt", h."Id") < (r."ResultAt", r."Id")
                            AND (h."WorkOrderRefId", h."PartNo", h."ProcessType")
                                IS DISTINCT FROM (r."WorkOrderRefId", r."PartNo", r."ProcessType")
                    )
                    AND NOT EXISTS (
                        SELECT 1 FROM machine_process_changes c
                        WHERE c."MachineRefId" = r."MachineRefId"
                            AND c."ChangedAt" > p."ResultAt" AND c."ChangedAt" <= r."ResultAt"
                    )
            ), measured AS (
                SELECT g."Id", g."MachineRefId", EXTRACT(EPOCH FROM g."ResultAt" - g.previous_at) AS elapsed,
                    CASE WHEN status.is_covered
                         THEN NULLIF(status.online_seconds, 0)
                    END AS active
                FROM gaps g
                CROSS JOIN LATERAL (
                    SELECT coverage @> tstzrange(g.previous_at, g."ResultAt", '[)') AS is_covered,
                        COALESCE((SELECT SUM(EXTRACT(EPOCH FROM upper(span) - lower(span)))
                                  FROM unnest(online_spans) AS span), 0) AS online_seconds
                    FROM (
                        SELECT range_agg(clipped) AS coverage,
                            range_agg(clipped) FILTER (WHERE s."Status" = {online}) AS online_spans
                        FROM machine_status_spans s
                        CROSS JOIN LATERAL (
                            SELECT tstzrange(GREATEST(s."StartAt", g.previous_at), LEAST(s."EndAt", g."ResultAt"), '[)') AS clipped
                        ) bounds
                        WHERE s."MachineRefId" = g."MachineRefId" AND s."ProcessType" = g."ProcessType"
                            AND s."StartAt" < g."ResultAt" AND s."EndAt" > g.previous_at
                    ) spans
                ) status
            )
            SELECT CASE WHEN {summarize} THEN NULL ELSE "Id" END AS "Id",
                "MachineRefId",
                AVG(elapsed)::float8 AS "ElapsedSeconds",
                AVG(active)::float8 AS "ActiveSeconds",
                COUNT(*)::int AS "EligibleSamples", COUNT(active)::int AS "MeasuredSamples"
            FROM measured
            GROUP BY 1, 2
            """).ToListAsync(ct);
    }
}
