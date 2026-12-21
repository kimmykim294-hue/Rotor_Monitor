using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.MES.Services;
using RotorMonitor.Api.Monitoring.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Extensions;
using RotorMonitor.Api.Options;


namespace RotorMonitor.Api.Endpoints;

public static class SystemJobEndpoints
{
    public static IEndpointRouteBuilder MapSystemJobEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/system/jobs", GetAsync).WithTags("System")
            .WithSummary("Background-job heartbeat, failures and queue backlog");
        endpoints.MapGet("/system/mes-delivery-queue", GetMesDeliveryQueueAsync).WithTags("System")
            .WithSummary("Pending MES deliveries, oldest received first by default");
        endpoints.MapPost("/system/mes-delivery-queue/{resultId:long}/cancel", CancelQueuedAsync)
            .RequireAuthorization().WithTags("System");
        endpoints.MapGet("/system/mes-delivery-failures/status", MesFailureBroadcastWorker.ReadAsync)
            .RequireAuthorization().WithTags("System");
        endpoints.MapGet("/system/mes-delivery-failures", GetMesDeliveryFailuresAsync).WithTags("System")
            .WithSummary("Paginated MES deliveries requiring operator attention");
        endpoints.MapPut("/system/mes-delivery-failures/{resultId:long}/visibility", SetVisibilityAsync)
            .RequireAuthorization().WithTags("System").WithSummary("Hide or restore one MES failure for all users");
        endpoints.MapGet("/system/mes-delivery-failures/orders", MesDeliveryRecheckService.PendingOrdersAsync)
            .RequireAuthorization().WithTags("System");
        endpoints.MapPost("/system/mes-delivery-failures/recheck", async (RotorMonitorDbContext db,
            ModelProfileService profiles, string? workOrder, CancellationToken token) =>
            Results.Ok(await new MesDeliveryRecheckService(db, profiles).RunAsync(token, workOrder)))
            .WithRequestTimeout("batch")
            .RequireAuthorization().WithTags("System").WithSummary("Reconcile failed deliveries against MES barcode history");
        endpoints.MapGet("/system/production-data-incomplete", GetIncompleteProductionDataAsync).WithTags("System")
            .WithSummary("Produced work orders with incomplete part or target data");
        endpoints.MapGet("/system/planning-preparation", GetPlanningPreparationAsync).WithTags("System")
            .WithSummary("Paginated schedules still in planning preparation");
        return endpoints;
    }

    private static async Task<IResult> GetAsync(RotorMonitorDbContext db, TimeProvider clock,
        MesTraffic traffic, IWebHostEnvironment environment,
        IOptions<JobControlOptions> options, int? jobPage, int? jobPageSize,
        bool? includePlanningRuns, int? planningPage, int? planningPageSize, CancellationToken token)
    {
        var workerPage = jobPage ?? 1; var workerSize = jobPageSize ?? 10;
        var runPage = planningPage ?? 1; var runSize = planningPageSize ?? 10;
        if (workerPage < 1 || runPage < 1 || workerSize is < 1 or > 100 || runSize is < 1 or > 100)
            return Results.BadRequest(new { error = "Pages must be at least 1 and page sizes must be between 1 and 100." });
        var now = clock.GetUtcNow();
        var rows = await db.Database.SqlQuery<JobRow>($"""
            SELECT job_name AS "JobName",instance_id AS "InstanceId",status AS "Status",
                last_started_at AS "LastStartedAt",last_completed_at AS "LastCompletedAt",
                last_succeeded_at AS "LastSucceededAt",last_heartbeat_at AS "LastHeartbeatAt",
                last_duration_ms AS "LastDurationMs",last_processed_count AS "LastProcessedCount",
                consecutive_failures AS "ConsecutiveFailures",last_error AS "LastError"
            FROM system_job_status ORDER BY job_name
            """).ToArrayAsync(token);
        static TimeSpan AllowedSilence(string job, int defaultMinutes) => job switch
        {
            "retention" => TimeSpan.FromMinutes(75),
            "database-monitoring" => TimeSpan.FromMinutes(Math.Max(defaultMinutes, 15)),
            "wo-group-backfill" => TimeSpan.MaxValue, // one-shot worker exits after completion
            _ => TimeSpan.FromMinutes(defaultMinutes)
        };
        var allJobs = rows.Select(x => new
        {
            x.JobName, x.InstanceId,
            status = now - x.LastHeartbeatAt > AllowedSilence(x.JobName, options.Value.StaleHeartbeatMinutes)
                ? "STALE" : x.Status,
            x.LastStartedAt, x.LastCompletedAt, x.LastSucceededAt, x.LastHeartbeatAt,
            x.LastDurationMs, x.LastProcessedCount, x.ConsecutiveFailures, x.LastError
        }).ToArray();
        var jobTotalPages = allJobs.Length == 0 ? 0 : (int)Math.Ceiling(allJobs.Length / (double)workerSize);
        var jobs = allJobs.Skip((workerPage - 1) * workerSize).Take(workerSize).ToArray();
        var queues = await db.Database.SqlQuery<QueueRow>($"""
            SELECT 'MES_DELIVERY'::text AS "QueueName",count(*)::bigint AS "PendingCount",min(received_at) AS "OldestAt"
            FROM mes_delivery WHERE state IN (1,2,3,4,7)
            UNION ALL
            SELECT 'MES_DELIVERY_FAILED',count(*)::bigint,min(updated_at)
            FROM mes_delivery d WHERE state IN (5,6,10,11)
                AND NOT EXISTS (SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL)
            UNION ALL
            SELECT queues.name, queues.pending, queues.oldest
            FROM (
                SELECT count(*) FILTER (WHERE "PreparationStatus" IN ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING')) AS active_count,
                    min("DpsStartDate") FILTER (WHERE "PreparationStatus" IN ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING')) AS active_at,
                    count(*) FILTER (WHERE "PreparationStatus"='RETRY_PENDING') AS retry_count,
                    min("DpsStartDate") FILTER (WHERE "PreparationStatus"='RETRY_PENDING') AS retry_at,
                    count(*) FILTER (WHERE "PreparationStatus" IN ('AUTH_REQUIRED','NEEDS_REVIEW')) AS attention_count,
                    min("DpsStartDate") FILTER (WHERE "PreparationStatus" IN ('AUTH_REQUIRED','NEEDS_REVIEW')) AS attention_at
                FROM planning_schedules
                WHERE "PreparationStatus" IN ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING',
                    'RETRY_PENDING','AUTH_REQUIRED','NEEDS_REVIEW')
            ) totals
            CROSS JOIN LATERAL (VALUES
                ('PLANNING_ACTIVE', active_count, active_at),
                ('PLANNING_RETRY', retry_count, retry_at),
                ('PLANNING_ATTENTION', attention_count, attention_at)
            ) AS queues(name, pending, oldest)
            UNION ALL
            SELECT 'PRODUCTION_DATA_INCOMPLETE',count(*)::bigint,min(w."FirstResultAt")
            FROM work_orders w WHERE w."FirstResultAt" IS NOT NULL
              AND EXISTS (SELECT 1 FROM planning_schedules p WHERE p."WorkOrderNumber"=w."WorkOrderNumber") AND (
                w."TargetQty" <= 0 OR NOT EXISTS (SELECT 1 FROM work_order_part_targets t WHERE t.work_order_id=w."Id")
                OR EXISTS (SELECT 1 FROM work_order_part_targets t WHERE t.work_order_id=w."Id"
                    AND (t.lookup_status<>2 OR t.plan_qty IS NULL OR t.plan_qty<=0
                        OR (NOT EXISTS (SELECT 1 FROM part_catalogs c WHERE c.part_no=upper(trim(t.part_no)))
                            AND NOT EXISTS (SELECT 1 FROM production_result_events e WHERE e."WorkOrderRefId"=w."Id"
                                AND upper(trim(e."PartNo"))=upper(trim(t.part_no))
                                AND e."PartName" IS NOT NULL AND trim(e."PartName")<>''))))
            )
            """).ToArrayAsync(token);
        var planningTotal = includePlanningRuns == true
            ? await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM planning_sync_runs").SingleAsync(token) : 0;
        var recentPlanningRuns = includePlanningRuns == true ? await db.Database.SqlQuery<PlanningRunRow>($"""
            SELECT sync_type AS "Type",status AS "Status",started_at AS "StartedAt",
                completed_at AS "CompletedAt",schedule_count AS "ScheduleCount",
                prepared_count AS "PreparedCount",error AS "Error"
            FROM planning_sync_runs ORDER BY started_at DESC OFFSET {(runPage - 1) * runSize} LIMIT {runSize}
            """).ToArrayAsync(token) : [];
        var planningTotalPages = planningTotal == 0 ? 0 : (int)Math.Ceiling(planningTotal / (double)runSize);
        var counts = await MesDeliveryHealth.ReadAsync(db, now, token);
        var mes = new
        {
            counts, network = traffic.Snapshot(),
            worker = allJobs.FirstOrDefault(job => job.JobName == "mes-delivery")?.status ?? "UNKNOWN",
            diskUsed = MesDeliveryHealth.DiskUsed(environment.ContentRootPath)
        };
        return Results.Ok(new { generatedAt = now, jobs, queues, recentPlanningRuns, mes,
            jobSummary = new { total = allJobs.Length, healthy = allJobs.Count(x => x.status is "HEALTHY" or "RUNNING" or "WAITING"),
                attention = allJobs.Count(x => x.status is not ("HEALTHY" or "RUNNING" or "WAITING")) },
            jobsPagination = Page(workerPage, workerSize, allJobs.Length, jobTotalPages),
            planningPagination = Page(runPage, runSize, planningTotal, planningTotalPages) });
    }

    // Keep this literal predicate aligned with the partial queue index.

    private static async Task<IResult> GetMesDeliveryQueueAsync(RotorMonitorDbContext db,
        int? page, int? pageSize, bool? newestFirst, CancellationToken token)
    {
        var requested = page ?? 1;
        var size = pageSize ?? 10;
        if (requested < 1 || size is < 1 or > 100)
            return Results.BadRequest(new { error = "Page must be at least 1 and page size must be between 1 and 100." });
        var total = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM mes_delivery WHERE state IN (1,2,3,4,7)
            """).SingleAsync(token);
        var pages = (int)Math.Ceiling(total / (double)size);
        var current = Math.Min(requested, Math.Max(1, pages));
        const string ascending = "received_at, result_id";
        const string descending = "received_at DESC, result_id DESC";
        const string template = """
            SELECT r.result_id AS "ResultId",r.wo AS "WorkOrder",r.process AS "Process",r.barcode AS "SerialNumber",
                r.part AS "PartNo",r.result AS "Result",
                COALESCE(l.hold_state,r.state) AS "State",
                r.attempts AS "Attempts",
                CASE WHEN l.wo IS NULL THEN r.detail ELSE
                    CASE WHEN l.hold_state='LINE_LOCKED' THEN 'MES line locked.'
                         WHEN l.hold_state='WO_PAUSED' THEN 'Planning paused this WO.'
                         WHEN l.hold_state='WO_NOT_OPEN' THEN 'Planning has not opened this WO.'
                         ELSE 'MES: MO IS NOT INLINE OR CLOSED.' END
                    || ' Next check: ' || to_char(l.next_retry_at AT TIME ZONE 'Asia/Bangkok','DD Mon HH24:MI') || ' (Bangkok).'
                END AS "Detail",r.received_at AS "ReceivedAt",r.updated_at AS "UpdatedAt",false AS "CanFixRoute"
            FROM (SELECT result_id FROM mes_delivery WHERE state IN (1,2,3,4,7)
                ORDER BY __ORDER__
                OFFSET {0} LIMIT {1}) pending
            JOIN mes_delivery_read r USING(result_id)
            LEFT JOIN active_mes_holds l ON l.wo=r.wo AND r.state IN ('QUEUED','WAITING_PROFILE')
                AND l.process=CASE r.process WHEN 'ACTIVE_BALANCE' THEN 1 WHEN 'AUTO_INSERT_MAGNET_RUBBER' THEN 2 END
            ORDER BY __ORDER__
            """;
        var sql = template.Replace("__ORDER__", newestFirst == true ? descending : ascending);
        var items = await db.Database.SqlQueryRaw<MesDeliveryRow>(sql, (current - 1) * size, size).ToArrayAsync(token);
        return Results.Ok(new { items, pagination = Page(current,size,total,pages) });
    }

    public sealed record CancelQueueRequest(DateTimeOffset UpdatedAt);

    private static async Task<IResult> CancelQueuedAsync(long resultId, CancelQueueRequest request,
        HttpContext context, RotorMonitorDbContext db, CancellationToken token)
    {
        var actor = UserIdentity.Actor(context.User);
        if (!AdminAccess.IsAdmin(context.User) || string.IsNullOrWhiteSpace(actor)) return Results.Forbid();
        if (resultId <= 0 || request.UpdatedAt == default)
            return Results.BadRequest(new { error = "Result ID and update time are required." });

        await using var tx = await db.Database.BeginTransactionAsync(token);
        var version = request.UpdatedAt.ToUniversalTime();
        var key = await db.Database.SqlQuery<string>($"""
            SELECT 'mes-delivery:' || wo || ':' || process AS "Value"
            FROM mes_delivery_read WHERE result_id={resultId} AND updated_at={version}
                AND state IN ('QUEUED','WAITING_PROFILE')
            """).SingleOrDefaultAsync(token);
        var conflict = Results.Conflict(new { error = "Delivery changed or is no longer waiting. Check the refreshed queue." });
        if (key == null) return conflict;
        if (!await db.Database.SqlQuery<bool>($"""SELECT pg_try_advisory_xact_lock(hashtextextended({key},0)) AS "Value" """).SingleAsync(token))
            return Results.Conflict(new { error = "MES is processing this order. Try again after it finishes." });

        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery SET state=mes_delivery_state_code('MANUAL_CANCELLED'),
                detail='Queue cancellation by ' || {actor}, next_retry_at=NULL, updated_at=now()
            WHERE result_id={resultId} AND updated_at={version} AND state IN (1,2)
            """, token);
        if (changed != 1) return conflict;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM mes_delivery_locks l USING mes_delivery cancelled
            WHERE cancelled.result_id={resultId} AND l.wo=cancelled.wo AND l.process=cancelled.process
              AND NOT EXISTS (SELECT FROM mes_delivery d WHERE d.wo=l.wo AND d.process=l.process
                  AND d.state IN (1,2,3,4,5,6,7,10,11))
            """, token);
        await tx.CommitAsync(token);
        return Results.Ok(new { resultId });
    }

    public sealed record VisibilityRequest(bool? Hidden, DateTimeOffset UpdatedAt);

    private static async Task<IResult> SetVisibilityAsync(long resultId, VisibilityRequest request,
        HttpContext context, RotorMonitorDbContext db, CancellationToken token)
    {
        if (request.Hidden is not bool hidden || request.UpdatedAt == default || resultId <= 0)
            return Results.BadRequest(new { error = "A valid failure, updatedAt and hidden flag are required." });
        var actor = context.User.Identity?.Name ?? context.User.FindFirst("sub")?.Value
            ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(actor)) return Results.Forbid();
        return await MesDeliveryRecheckService.SetHiddenAsync(db, resultId, request.UpdatedAt, hidden, actor, token)
            ? Results.Ok(new { resultId, hidden })
            : Results.Conflict(new { error = "This delivery changed or is being processed. Refresh and try again." });
    }

    private static async Task<IResult> GetMesDeliveryFailuresAsync(RotorMonitorDbContext db, int? page, int? pageSize,
        CancellationToken token, bool hiddenView = false)
    {
        var currentPage = page ?? 1; var size = pageSize ?? 10;
        if (currentPage < 1 || size is < 1 or > 100)
            return Results.BadRequest(new { error = "Page must be at least 1 and page size must be between 1 and 100." });
        var total = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM mes_delivery d WHERE state IN (5,6,10,11)
              AND EXISTS (SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL) = {hiddenView}
            """).SingleAsync(token);
        var items = await db.Database.SqlQuery<MesDeliveryRow>($"""
            SELECT result_id AS "ResultId",wo AS "WorkOrder",process AS "Process",barcode AS "SerialNumber",
                part AS "PartNo",result AS "Result",state AS "State",attempts AS "Attempts",
                detail AS "Detail",received_at AS "ReceivedAt",updated_at AS "UpdatedAt",
                (EXISTS(SELECT FROM mes_fixable_route f WHERE f.result_id=d.result_id)
                 OR (d.state='NEEDS_REVIEW' AND d.detail LIKE 'No active catalog group with a usable station on %'
                    AND EXISTS (SELECT FROM mes_delivery m WHERE m.result_id=d.result_id AND m.next_retry_at IS NULL)
                    AND EXISTS (SELECT FROM mes_wo_attempt a WHERE a.result_id=d.result_id)
                    AND NOT EXISTS (SELECT FROM mes_wo_attempt a WHERE a.result_id=d.result_id AND
                        (a.state<>mes_attempt_state_code('REJECTED') OR a.http_status IS DISTINCT FROM 400
                         OR coalesce(a.response,'') NOT ILIKE '%MO IS NOT INLINE OR CLOSED%')))) AS "CanFixRoute"
            FROM mes_delivery_read d WHERE state IN ('GROUP_NOT_FOUND','SEND_FAILED','NEEDS_REVIEW','UNVERIFIED')
              AND EXISTS (SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL) = {hiddenView}
            ORDER BY updated_at DESC,result_id DESC OFFSET {(currentPage - 1) * size} LIMIT {size}
            """).ToArrayAsync(token);
        var totalPages = total == 0 ? 0 : (int)Math.Ceiling(total / (double)size);
        return Results.Ok(new { items, pagination = Page(currentPage,size,total,totalPages) });
    }

    private static async Task<IResult> GetIncompleteProductionDataAsync(RotorMonitorDbContext db,
        int? page, int? pageSize, CancellationToken token)
    {
        var currentPage = page ?? 1; var size = pageSize ?? 10;
        if (currentPage < 1 || size is < 1 or > 100)
            return Results.BadRequest(new { error = "Page must be at least 1 and page size must be between 1 and 100." });
        const string condition = """
            w."FirstResultAt" IS NOT NULL
            AND EXISTS (SELECT 1 FROM planning_schedules p WHERE p."WorkOrderNumber"=w."WorkOrderNumber")
            AND (w."TargetQty" <= 0
            OR NOT EXISTS (SELECT 1 FROM work_order_part_targets t WHERE t.work_order_id=w."Id")
            OR EXISTS (SELECT 1 FROM work_order_part_targets t WHERE t.work_order_id=w."Id"
                AND (t.lookup_status<>2 OR t.plan_qty IS NULL OR t.plan_qty<=0
                    OR (NOT EXISTS (SELECT 1 FROM part_catalogs c WHERE c.part_no=upper(trim(t.part_no)))
                        AND NOT EXISTS (SELECT 1 FROM production_result_events e WHERE e."WorkOrderRefId"=w."Id"
                            AND upper(trim(e."PartNo"))=upper(trim(t.part_no))
                            AND e."PartName" IS NOT NULL AND trim(e."PartName")<>'')))))
            """;
        var total = await db.Database.SqlQueryRaw<int>("SELECT count(*)::integer AS \"Value\" FROM work_orders w WHERE " + condition)
            .SingleAsync(token);
        var items = await db.Database.SqlQueryRaw<IncompleteProductionRow>("""
            SELECT w."Id" AS "WorkOrderId",w."WorkOrderNumber" AS "WorkOrder",w."Model" AS "Model",
                w."FirstResultAt" AS "FirstResultAt",w."LastResultAt" AS "LastResultAt",
                (w."TargetQty"<=0) AS "MissingWoTarget",
                NOT EXISTS (SELECT 1 FROM work_order_part_targets t WHERE t.work_order_id=w."Id") AS "MissingPartNo",
                EXISTS (SELECT 1 FROM work_order_part_targets t WHERE t.work_order_id=w."Id"
                    AND (t.lookup_status<>2 OR t.plan_qty IS NULL OR t.plan_qty<=0)) AS "MissingPartTarget",
                EXISTS (SELECT 1 FROM work_order_part_targets t WHERE t.work_order_id=w."Id"
                    AND NOT EXISTS (SELECT 1 FROM part_catalogs c WHERE c.part_no=upper(trim(t.part_no)))
                    AND NOT EXISTS (SELECT 1 FROM production_result_events e WHERE e."WorkOrderRefId"=w."Id"
                        AND upper(trim(e."PartNo"))=upper(trim(t.part_no)) AND e."PartName" IS NOT NULL
                        AND trim(e."PartName")<>'')) AS "MissingPartName",
                (SELECT string_agg(DISTINCT t.part_no,', ' ORDER BY t.part_no) FROM work_order_part_targets t
                    WHERE t.work_order_id=w."Id") AS "PartNumbers",
                (SELECT string_agg(DISTINCT t.last_lookup_error,' | ') FROM work_order_part_targets t
                    WHERE t.work_order_id=w."Id" AND t.last_lookup_error IS NOT NULL) AS "LastError"
            FROM work_orders w WHERE 
            """ + condition + """
            ORDER BY w."FirstResultAt" DESC,w."Id" DESC OFFSET {0} LIMIT {1}
            """, (currentPage - 1) * size, size).ToArrayAsync(token);
        var totalPages = total == 0 ? 0 : (int)Math.Ceiling(total / (double)size);
        return Results.Ok(new { items, pagination = Page(currentPage,size,total,totalPages) });
    }

    private static async Task<IResult> GetPlanningPreparationAsync(RotorMonitorDbContext db,
        int? page, int? pageSize, string? category, CancellationToken token)
    {
        var currentPage = page ?? 1; var size = pageSize ?? 10;
        if (currentPage < 1 || size is < 1 or > 100)
            return Results.BadRequest(new { error = "Page must be at least 1 and page size must be between 1 and 100." });
        var statuses = category?.ToUpperInvariant() switch
        {
            "ACTIVE" => new[] { "WAITING_TARGET", "PARTS_READY", "DISCOVERED", "PREPARING" },
            "RETRY" => new[] { "RETRY_PENDING" },
            "ATTENTION" => new[] { "AUTH_REQUIRED", "NEEDS_REVIEW" },
            "OVERDUE" => new[] { "OVERDUE_WAITING" },
            "EXPIRED" => new[] { "EXPIRED_UNUSED" },
            _ => new[] { "WAITING_TARGET", "PARTS_READY", "DISCOVERED", "PREPARING", "RETRY_PENDING",
                "AUTH_REQUIRED", "NEEDS_REVIEW", "OVERDUE_WAITING" }
        };
        var run = await db.Database.SqlQuery<PlanningRunWindow>($"""
            SELECT id AS "Id",sync_type AS "Type",status AS "Status",started_at AS "StartedAt",
                completed_at AS "CompletedAt",schedule_count AS "ScheduleCount",
                prepared_count AS "PreparedCount",error AS "Error"
            FROM planning_sync_runs
            WHERE completed_at IS NOT NULL
            ORDER BY started_at DESC,id DESC LIMIT 1
            """).SingleOrDefaultAsync(token);
        // This is an operational backlog, not a report for only the latest sync.
        // Waiting for Planning to open a WO requires no preparation action.
        var total = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM planning_schedules
            WHERE "PreparationStatus"=ANY({statuses})
            """).SingleAsync(token);
        var statusCounts = await db.Database.SqlQuery<PlanningStatusCount>($"""
            SELECT "PreparationStatus" AS "Status",count(*)::integer AS "Count"
            FROM planning_schedules
            WHERE "PreparationStatus" IN ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING',
                'RETRY_PENDING','AUTH_REQUIRED','NEEDS_REVIEW')
                OR "PreparationStatus" IN ('OVERDUE_WAITING','EXPIRED_UNUSED')
            GROUP BY "PreparationStatus"
            """).ToArrayAsync(token);
        var items = await db.Database.SqlQuery<PlanningPreparationRow>($"""
            SELECT "Id" AS "Id","WorkOrderNumber" AS "WorkOrder","Model" AS "Model",
                "LineCode" AS "LineCode","SourceType" AS "SourceType","DpsStartDate" AS "ProductionDate",
                "PreparationStatus" AS "Status","AttemptCount" AS "AttemptCount",
                "NextRetryAt" AS "NextRetryAt","LastError" AS "LastError","LastSyncedAt" AS "LastSyncedAt"
                ,"ExpiredAt" AS "ExpiredAt"
            FROM planning_schedules WHERE "PreparationStatus"=ANY({statuses})
            ORDER BY CASE "PreparationStatus"
                WHEN 'AUTH_REQUIRED' THEN 0 WHEN 'NEEDS_REVIEW' THEN 0
                WHEN 'RETRY_PENDING' THEN 1 ELSE 2 END,
                "DpsStartDate" ASC,"Id" ASC
            OFFSET {(currentPage - 1) * size} LIMIT {size}
            """).ToArrayAsync(token);
        var totalPages = total == 0 ? 0 : (int)Math.Ceiling(total / (double)size);
        var counts = statusCounts.ToDictionary(x => x.Status, x => x.Count);
        var active = new[] { "WAITING_TARGET", "PARTS_READY", "DISCOVERED", "PREPARING" }
            .Sum(status => counts.GetValueOrDefault(status));
        var retry = counts.GetValueOrDefault("RETRY_PENDING");
        var attention = new[] { "AUTH_REQUIRED", "NEEDS_REVIEW" }
            .Sum(status => counts.GetValueOrDefault(status));
        var expired = counts.GetValueOrDefault("EXPIRED_UNUSED");
        var overdue = counts.GetValueOrDefault("OVERDUE_WAITING");
        return Results.Ok(new { items, syncRun = run,
            summary = new { total = active + retry + attention + overdue, active, retry, attention, overdue, expired },
            pagination = Page(currentPage,size,total,totalPages) });
    }

    private static object Page(int page, int pageSize, int totalItems, int totalPages) => new
        { page, pageSize, totalItems, totalPages, hasPreviousPage = page > 1, hasNextPage = page < totalPages };

    private sealed record JobRow(string JobName, string InstanceId, string Status,
        DateTimeOffset? LastStartedAt, DateTimeOffset? LastCompletedAt, DateTimeOffset? LastSucceededAt,
        DateTimeOffset LastHeartbeatAt, long? LastDurationMs, int LastProcessedCount,
        int ConsecutiveFailures, string? LastError);
    private sealed record QueueRow(string QueueName, long PendingCount, DateTimeOffset? OldestAt);
    private sealed record PlanningRunRow(string Type, string Status, DateTimeOffset StartedAt,
        DateTimeOffset? CompletedAt, int ScheduleCount, int PreparedCount, string? Error);
    private sealed record MesDeliveryRow(long ResultId,string WorkOrder,string Process,string SerialNumber,
        string PartNo,string Result,string State,int Attempts,string? Detail,DateTimeOffset ReceivedAt,DateTimeOffset UpdatedAt,bool CanFixRoute);
    private sealed record IncompleteProductionRow(long WorkOrderId,string WorkOrder,string Model,
        DateTimeOffset FirstResultAt,DateTimeOffset? LastResultAt,bool MissingWoTarget,bool MissingPartNo,
        bool MissingPartTarget,bool MissingPartName,string? PartNumbers,string? LastError);
    private sealed record PlanningPreparationRow(long Id,string WorkOrder,string Model,string LineCode,
        string SourceType,DateTimeOffset ProductionDate,string Status,int AttemptCount,
        DateTimeOffset? NextRetryAt,string? LastError,DateTimeOffset LastSyncedAt,DateTimeOffset? ExpiredAt);
    private sealed record PlanningRunWindow(long Id,string Type,string Status,DateTimeOffset StartedAt,
        DateTimeOffset? CompletedAt,int ScheduleCount,int PreparedCount,string? Error);
    private sealed record PlanningStatusCount(string Status,int Count);
}
