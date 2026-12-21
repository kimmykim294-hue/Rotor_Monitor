using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Endpoints;

public static class MesRouteEndpoints
{
    public static void MapMesRoutes(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/mes/routes").RequireAuthorization().WithTags("MES route history");
        group.MapGet("", ListAsync);
        group.MapGet("/{wo}/summary", SummaryAsync);
        group.MapGet("/{wo}/timeline", (RotorMonitorDbContext db, string wo, long? planId, long? before, CancellationToken token)
            => EventsAsync(db, wo, planId, before, false, token));
        group.MapGet("/{wo}/history", (RotorMonitorDbContext db, string wo, long? planId, long? before, CancellationToken token)
            => EventsAsync(db, wo, planId, before, true, token));
    }

    public sealed record OrderRow(string WorkOrder, string Model, int Parts, string Groups, string Status, DateTimeOffset CreatedAt);
    public sealed record PlanRow(long Id, string Part, short Process, string Line, int Target, string Groups);
    public sealed record EventRow(long Id, long PlanId, Guid TraceId, string Kind, short Status, DateTimeOffset At,
        string? Serial, string? Machine, string? Group, string? Station, string Details);
    public sealed record Totals(string? Part, string Process, int Sent, int Queued, int Waiting, int Failed,
        int Other, int? Target, string? Groups, string? Hold, DateTimeOffset? NextRetry, DateTimeOffset? LastSent);

    public static async Task<IResult> ListAsync(RotorMonitorDbContext db, string? search, string? status, int? page, CancellationToken token)
    {
        var term = search?.Trim() ?? "";
        var filter = status ?? "";
        if (term.Length > 100 || page is < 1 or > 100000 || filter is not ("" or "Verified" or "Partial" or "Pending" or "Needs review"))
            return Results.BadRequest(new { error = "Invalid route filter." });
        var offset = ((page ?? 1) - 1) * 20;
        var rows = await db.Database.SqlQuery<OrderRow>($"""
            WITH orders AS (
              SELECT w."WorkOrderNumber" AS "WorkOrder",w."Model" AS "Model",count(DISTINCT p.part)::int AS "Parts",
                max(p.created_at) AS "CreatedAt",
                coalesce(string_agg(DISTINCT r.group_name,', ' ORDER BY r.group_name)
                    FILTER (WHERE r.verified AND NOT r.rejected AND r.stop_reason IS NULL),'') AS "Groups",
                CASE WHEN count(DISTINCT p.id) FILTER (WHERE r.verified AND NOT r.rejected AND r.stop_reason IS NULL)=count(DISTINCT p.id)
                    THEN 'Verified'
                    WHEN bool_or(r.verified AND NOT r.rejected AND r.stop_reason IS NULL) THEN 'Partial'
                    WHEN bool_or(r.rejected OR r.stop_reason IS NOT NULL) OR bool_or(last_event.status=3) THEN 'Needs review'
                    ELSE 'Pending' END AS "Status"
              FROM mes_wo_plan p JOIN work_orders w ON w."Id"=p.work_order_id
              LEFT JOIN mes_wo_route r ON r.plan_id=p.id
              LEFT JOIN LATERAL (SELECT status FROM mes_route_events WHERE plan_id=p.id ORDER BY id DESC LIMIT 1) last_event ON true
              WHERE {term}='' OR strpos(lower(w."WorkOrderNumber"),lower({term}))>0 OR strpos(lower(w."Model"),lower({term}))>0
              GROUP BY w."Id"
            )
            SELECT * FROM orders WHERE {filter}='' OR "Status"={filter}
            ORDER BY "CreatedAt" DESC,"WorkOrder" LIMIT 21 OFFSET {offset}
            """).ToArrayAsync(token);
        return Results.Ok(new { items = rows.Take(20), hasNext = rows.Length > 20 });
    }

    public static async Task<IResult> EventsAsync(RotorMonitorDbContext db, string wo, long? planId, long? before,
        bool history, CancellationToken token)
    {
        var plans = await db.Database.SqlQuery<PlanRow>($"""
            SELECT p.id AS "Id",p.part AS "Part",p.process AS "Process",p.line AS "Line",p.part_target AS "Target",
                coalesce(string_agg(r.group_name,', ' ORDER BY r.ordinal)
                    FILTER (WHERE r.verified AND NOT r.rejected AND r.stop_reason IS NULL),'') AS "Groups"
            FROM mes_wo_plan p JOIN work_orders w ON w."Id"=p.work_order_id
            LEFT JOIN mes_wo_route r ON r.plan_id=p.id
            WHERE w."WorkOrderNumber"={wo} GROUP BY p.id ORDER BY p.process,p.part,p.line
            """).ToArrayAsync(token);
        var ids = plans.Where(p => !planId.HasValue || p.Id == planId).Select(p => p.Id).ToArray();
        var cursor = before ?? long.MaxValue;
        var rows = await db.Database.SqlQuery<EventRow>($"""
            SELECT e.id AS "Id",e.plan_id AS "PlanId",e.trace_id AS "TraceId",e.event_type AS "Kind",
              e.status AS "Status",e.created_at AS "At",s."SerialNumber" AS "Serial",m."MachineName" AS "Machine",
              coalesce(e.details->>'group',later.details->>'previousGroup',r.group_name) AS "Group",
              coalesce(e.details->>'station',later.details->>'previousStation',r.station) AS "Station",e.details::text AS "Details"
            FROM mes_route_events e
            LEFT JOIN mes_wo_route r ON r.id=e.route_id
            LEFT JOIN production_result_events s ON s."Id"=e.result_id
            LEFT JOIN machines m ON m."Id"=s."MachineRefId"
            LEFT JOIN LATERAL (SELECT details FROM mes_route_events x WHERE x.route_id=e.route_id
              AND x.id>e.id AND x.event_type='DESTINATION_CHANGED' ORDER BY x.id LIMIT 1) later ON true
            WHERE e.plan_id=ANY({ids}) AND e.id<{cursor}
              AND (NOT {history} OR e.event_type NOT IN ('TRIAL_RESPONSE','YIELD_CHECK','ROUTE_LOOKUP'))
            ORDER BY e.id DESC LIMIT 101
            """).ToArrayAsync(token);
        return Results.Ok(new { plans, items = rows.Take(100), hasNext = rows.Length > 100 });
    }

    public static async Task<IResult> SummaryAsync(RotorMonitorDbContext db, string wo, CancellationToken token)
    {
        var rows = await db.Database.SqlQuery<Totals>($"""
            SELECT d.part AS "Part",d.process AS "Process",
                count(*) FILTER (WHERE d.state='SENT')::int AS "Sent",
                count(*) FILTER (WHERE d.state='QUEUED' AND h.wo IS NULL)::int AS "Queued",
                count(*) FILTER (WHERE d.state IN ('WAITING_PROFILE','VERIFYING_GROUP','SENDING','SENT_PENDING_PROFILE')
                  OR (d.state='QUEUED' AND h.wo IS NOT NULL))::int AS "Waiting",
                count(*) FILTER (WHERE d.state IN ('GROUP_NOT_FOUND','SEND_FAILED','NEEDS_REVIEW','UNVERIFIED'))::int AS "Failed",
                count(*) FILTER (WHERE d.state IN ('WO_FULL','MES_FULL','MES_CLOSED','RECOVERED','MANUAL_CANCELLED'))::int AS "Other",
                (SELECT CASE WHEN count(DISTINCT p.part_target)=1 THEN max(p.part_target) END
                 FROM mes_wo_plan p JOIN work_orders w ON w."Id"=p.work_order_id
                 WHERE w."WorkOrderNumber"={wo} AND p.part=d.part
                    AND p.process=CASE d.process WHEN 'ACTIVE_BALANCE' THEN 1 ELSE 2 END) AS "Target",
                (SELECT string_agg(DISTINCT r.group_name,', ' ORDER BY r.group_name)
                 FROM mes_wo_plan p JOIN work_orders w ON w."Id"=p.work_order_id JOIN mes_wo_route r ON r.plan_id=p.id
                 WHERE w."WorkOrderNumber"={wo} AND p.part=d.part
                    AND p.process=CASE d.process WHEN 'ACTIVE_BALANCE' THEN 1 ELSE 2 END
                    AND r.verified AND NOT r.rejected AND r.stop_reason IS NULL) AS "Groups",
                max(h.hold_state) AS "Hold",min(h.next_retry_at) AS "NextRetry",
                max(d.updated_at) FILTER (WHERE d.state='SENT') AS "LastSent"
            FROM mes_delivery_read d LEFT JOIN active_mes_holds h ON h.wo=d.wo AND d.state IN ('QUEUED','WAITING_PROFILE')
                AND h.process=CASE d.process WHEN 'ACTIVE_BALANCE' THEN 1 ELSE 2 END
            WHERE d.wo={wo} AND d.state<>'EXCLUDED_NG'
            GROUP BY d.part,d.process ORDER BY d.process,d.part
            """).ToArrayAsync(token);
        return Results.Ok(rows);
    }
}
