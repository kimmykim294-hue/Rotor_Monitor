using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Services;

namespace RotorMonitor.Api.Endpoints;

public static class PlanningEndpoints
{
    public static RouteGroupBuilder MapPlanningEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/planning/upcoming", UpcomingAsync)
            .WithTags("Planning").WithSummary("List prepared upcoming work orders grouped by planning line");
        group.MapGet("/planning/lines", LinesAsync)
            .WithTags("Planning").WithSummary("List available managed planning lines");
        group.MapGet("/planning/status", StatusAsync)
            .WithTags("Planning").WithSummary("Get planning preparation and synchronization health");
        group.MapPost("/planning/sync", SyncAsync)
            .WithTags("Planning").WithSummary("Run an on-demand planning synchronization");
        group.MapPost("/planning/search-work-order", SearchWorkOrderAsync)
            .WithTags("Planning").WithSummary("Find and refresh one work order from the planning source");
        return group;
    }

    private static async Task<IResult> UpcomingAsync(
        [FromQuery] string? lineCode, [FromQuery] int? days, [FromQuery] string? workOrder,
        RotorMonitorDbContext db, TimeProvider clock, CancellationToken token)
    {
        var exactWorkOrder = workOrder?.Trim();
        if (string.IsNullOrWhiteSpace(exactWorkOrder) && string.IsNullOrWhiteSpace(lineCode))
            return Results.BadRequest(new { error = "lineCode is required. Select a line before loading schedules." });
        var range = days ?? 7;
        if (range is < 1 or > 14) return Results.BadRequest(new { error = "days must be between 1 and 14." });
        var now = clock.GetUtcNow();
        var to = now.AddDays(range);
        var query = db.PlanningSchedules.AsNoTracking()
            .Where(x => x.WorkOrderRecord == null || x.WorkOrderRecord.Status == "ACTIVE");
        query = !string.IsNullOrWhiteSpace(exactWorkOrder)
            ? query.Where(x => x.WorkOrderNumber == exactWorkOrder)
            : query.Where(x => x.MesTargetDate >= now && x.MesTargetDate <= to && x.LineCode == lineCode!.Trim());
        var rows = await query.OrderBy(x => x.MesTargetDate).ThenBy(x => x.SourceScheduleId).Take(1000)
            .Select(x => new
            {
                x.Id, x.WorkOrderRefId, x.SourceScheduleId, x.ScheduleNo, x.LineCode, x.MesTargetDate, x.MesStartDate,
                workOrder = x.WorkOrderNumber, x.Model,
                targetQty = x.WorkOrderRefId == null ? x.TargetQtySnapshot : x.WorkOrderRecord!.TargetQty, x.PreparationStatus,
                x.PartTargetsReady, x.ModelProfileFound, x.ProfileRouteReady,
                x.ReadyForProduction, x.ReadyForMesDelivery, x.LastError, x.PreparedAt, x.LastSyncedAt
            }).ToListAsync(token);
        var ids = rows.Where(x => x.WorkOrderRefId.HasValue).Select(x => x.WorkOrderRefId!.Value).ToArray();
        var counts = ids.Length == 0 ? [] : await db.Database.SqlQuery<PartCountRow>($"""
            SELECT work_order_id AS "WorkOrderId",part_count AS "PartCount"
            FROM work_order_part_catalogs WHERE work_order_id=ANY({ids})
            """).ToArrayAsync(token);
        var partCounts = counts.ToDictionary(x => x.WorkOrderId, x => x.PartCount);
        var targets = ids.Length == 0 ? [] : await db.Database.SqlQuery<PartTargetRow>($"""
            SELECT work_order_id AS "WorkOrderId",part_no AS "PartNo",plan_qty AS "PlanQty"
            FROM work_order_part_targets WHERE work_order_id=ANY({ids}) ORDER BY part_no
            """).ToArrayAsync(token);
        var partTargets = targets.GroupBy(x => x.WorkOrderId).ToDictionary(x => x.Key,
            x => x.Select(y => new PartDisplay(y.PartNo, y.PlanQty, null)).ToArray());
        var progressRows = ids.Length == 0 ? [] : await db.Database.SqlQuery<ProductionProgressRow>($"""
            SELECT work_order_id AS "WorkOrderId",process AS "Process",sum(current_pass_qty)::bigint AS "PassQty"
            FROM work_order_part_progress WHERE work_order_id=ANY({ids}) GROUP BY work_order_id,process
            """).ToArrayAsync(token);
        var productionProgress = progressRows.GroupBy(x => x.WorkOrderId)
            .ToDictionary(x => x.Key, x => x.Max(y => y.PassQty));
        var scheduleIds = rows.Select(x => x.Id).ToArray();
        var stagedTargets = scheduleIds.Length == 0 ? [] : await db.Database.SqlQuery<StagedPartTargetRow>($"""
            SELECT planning_schedule_id AS "PlanningScheduleId",part_no AS "PartNo",plan_qty AS "PlanQty"
            FROM planning_schedule_part_targets WHERE planning_schedule_id=ANY({scheduleIds}) ORDER BY part_no
            """).ToArrayAsync(token);
        var stagedPartTargets = stagedTargets.GroupBy(x => x.PlanningScheduleId).ToDictionary(x => x.Key,
            x => x.Select(y => new PartDisplay(y.PartNo, y.PlanQty, null)).ToArray());
        var partNumbers = targets.Select(x => x.PartNo).Concat(stagedTargets.Select(x => x.PartNo))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var models = rows.Select(x => x.Model).Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var knownNames = partNumbers.Length == 0 ? [] : await db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.PartNo != null && partNumbers.Contains(x.PartNo) && x.PartName != null && x.PartName != "" &&
                x.WorkOrderRecord != null && models.Contains(x.WorkOrderRecord.Model))
            .Select(x => new KnownPartName(x.WorkOrderRecord!.Model, x.PartNo!, x.PartName!, x.ResultAt, 1))
            .ToListAsync(token);
        if (partNumbers.Length != 0)
            knownNames.AddRange(await db.Database.SqlQuery<KnownPartName>($"""
                SELECT ''::text AS "Model",part_no AS "PartNo",part_name AS "PartName",
                    updated_at AS "At",3 AS "Priority" FROM part_catalogs WHERE part_no=ANY({partNumbers})
                """).ToListAsync(token));
        if (partNumbers.Length != 0)
            knownNames.AddRange(await db.ModelProfiles.AsNoTracking().Where(x => models.Contains(x.ModelName))
                .SelectMany(x => x.Routes.Where(r => r.PartNoCondition != null && partNumbers.Contains(r.PartNoCondition) &&
                    r.PartNameCondition != null && r.PartNameCondition != "")
                    .Select(r => new KnownPartName(x.ModelName, r.PartNoCondition!, r.PartNameCondition!, x.UpdatedAt, 2)))
                .ToListAsync(token));
        var generalNames = knownNames.Where(x => x.Model == "").GroupBy(x => x.PartNo.ToUpper())
            .ToDictionary(x => x.Key, x => x.OrderByDescending(y => y.At).First().PartName);
        var names = knownNames.Where(x => x.Model != "").GroupBy(x => (x.Model.ToUpper(), x.PartNo.ToUpper()))
            .ToDictionary(x => x.Key, x => x.OrderByDescending(y => y.Priority).ThenByDescending(y => y.At)
                .Select(y => y.PartName).First());
        PartDisplay[] WithNames(string model, PartDisplay[] values) => values.Select(x => x with
            { PartName = generalNames.GetValueOrDefault(x.PartNo.ToUpper()) ??
                names.GetValueOrDefault((model.ToUpper(), x.PartNo.ToUpper())) }).ToArray();
        var items = rows.Select(x => new
        {
            x.Id, x.SourceScheduleId, x.ScheduleNo, x.LineCode, x.MesTargetDate, x.MesStartDate,
            x.workOrder, x.Model, x.targetQty, x.PreparationStatus, x.PartTargetsReady,
            x.ModelProfileFound, x.ProfileRouteReady, x.ReadyForProduction, x.ReadyForMesDelivery,
            x.LastError, x.PreparedAt, x.LastSyncedAt,
            partCount = x.WorkOrderRefId.HasValue ? partCounts.GetValueOrDefault(x.WorkOrderRefId.Value) : 0,
            partTargetTotal = x.WorkOrderRefId.HasValue && partTargets.TryGetValue(x.WorkOrderRefId.Value, out var values)
                ? values.Sum(y => (long)y.PlanQty)
                : stagedPartTargets.TryGetValue(x.Id, out var stagedValues) ? stagedValues.Sum(y => (long)y.PlanQty) : 0,
            productionQty = x.WorkOrderRefId.HasValue ? productionProgress.GetValueOrDefault(x.WorkOrderRefId.Value) : 0,
            partTargets = WithNames(x.Model, x.WorkOrderRefId.HasValue && partTargets.TryGetValue(x.WorkOrderRefId.Value, out var targetValues)
                ? targetValues : stagedPartTargets.GetValueOrDefault(x.Id, []))
        }).ToArray();
        var lines = items.GroupBy(x => string.IsNullOrWhiteSpace(x.LineCode) ? "UNASSIGNED" : x.LineCode)
            .OrderBy(x => x.Key).Select(x => new { lineCode = x.Key, items = x.ToArray() }).ToArray();
        return Results.Ok(new { generatedAt = now, from = now, to, count = rows.Count, lines });
    }

    private static async Task<IResult> SearchWorkOrderAsync([FromQuery] string? workOrder,
        PlanningApiClient client, PlanningPreparationService preparation, MesSessionStore sessions,
        CancellationToken token)
    {
        var value = workOrder?.Trim();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 100)
            return Results.BadRequest(new { error = "Enter a valid work order number." });
        var session = await sessions.GetLatestActiveAsync(token);
        if (session?.AccessToken is null)
            return Results.Unauthorized();
        var schedules = await client.GetByWorkOrderAsync(value, session.AccessToken, token);
        if (schedules.Length == 0)
            return Results.NotFound(new { error = $"Work order {value} was not found on a managed planning line." });
        foreach (var schedule in schedules)
            await preparation.UpsertAndPrepareAsync(schedule, session, token);
        return Results.Ok(new { workOrder = value, count = schedules.Length,
            lineCodes = schedules.Select(x => x.LineCode).Distinct().Order().ToArray() });
    }

    private static async Task<IResult> LinesAsync(RotorMonitorDbContext db, TimeProvider clock, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var lines = await db.PlanningSchedules.AsNoTracking()
            .Where(x => x.MesTargetDate >= now && x.MesTargetDate <= now.AddDays(14))
            .Select(x => x.LineCode).Where(x => x != "").Distinct().OrderBy(x => x).ToArrayAsync(token);
        return Results.Ok(new { lines });
    }

    private static async Task<IResult> StatusAsync(RotorMonitorDbContext db, TimeProvider clock, CancellationToken token)
    {
        var preparation = await db.PlanningSchedules.AsNoTracking().GroupBy(x => x.PreparationStatus)
            .Select(x => new { status = x.Key, count = x.Count(), oldestTargetAt = x.Min(y => y.MesTargetDate) })
            .OrderBy(x => x.status).ToListAsync(token);
        var runs = await db.Database.SqlQuery<RunRow>($"""
            SELECT sync_type AS "SyncType",slot_key AS "SlotKey",status AS "Status",started_at AS "StartedAt",
                completed_at AS "CompletedAt",schedule_count AS "ScheduleCount",prepared_count AS "PreparedCount",error AS "Error"
            FROM planning_sync_runs ORDER BY started_at DESC LIMIT 20
            """).ToListAsync(token);
        return Results.Ok(new { generatedAt = clock.GetUtcNow(), preparation, recentRuns = runs });
    }

    private static async Task<IResult> SyncAsync([FromQuery] int? days,
        PlanningSyncService service, TimeProvider clock, CancellationToken token)
    {
        var range = days ?? 7;
        if (range is < 1 or > 14) return Results.BadRequest(new { error = "days must be between 1 and 14." });
        var now = clock.GetUtcNow();
        // planning_sync_runs.slot_key is varchar(40). A timestamp plus the full
        // 32-character GUID was 47 characters and failed before the API call.
        var slot = $"{now:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..31];
        // An explicit synchronization refreshes the complete supported planning
        // horizon. The selected 3/7/14-day window controls only what the user
        // views; coupling it to ingestion can leave a row with its legacy MES
        // target date until that DPS date enters the smaller selected window.
        const int synchronizationHorizonDays = 14;
        var completed = await service.RunAsync("MANUAL", slot, now, now.AddDays(synchronizationHorizonDays), token);
        return completed ? Results.Ok(new { completed = true }) : Results.Conflict(new
            { completed = false, error = "Planning sync did not complete. Check planning status and login token." });
    }

    private sealed record RunRow(string SyncType, string SlotKey, string Status, DateTimeOffset StartedAt,
        DateTimeOffset? CompletedAt, int ScheduleCount, int PreparedCount, string? Error);
    private sealed record PartCountRow(long WorkOrderId, int PartCount);
    private sealed record PartTargetRow(long WorkOrderId, string PartNo, int PlanQty);
    private sealed record StagedPartTargetRow(long PlanningScheduleId, string PartNo, int PlanQty);
    private sealed record PartDisplay(string PartNo, int PlanQty, string? PartName);
    private sealed record KnownPartName(string Model, string PartNo, string PartName, DateTimeOffset At, int Priority);
    private sealed record ProductionProgressRow(long WorkOrderId, short Process, long PassQty);
}
