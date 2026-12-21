using System.Text.Json;
using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Planning.Services;
using RotorMonitor.Api.Production.Services;
using Microsoft.AspNetCore.Mvc;
using RotorMonitor.Api.Contracts;

using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Endpoints;

public static class WorkOrderEndpoints
{
    public static RouteGroupBuilder MapWorkOrderEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/work-orders/{workOrder}/complete-process", (string workOrder, ManualCloseRequest input,
            HttpContext http, RetentionMaintenanceService retention, WorkOrderCompletionNotifier notifier,
            CancellationToken ct) =>
            retention.CloseProcessAsync(workOrder, input, http.User, notifier, ct))
            .RequireAuthorization(policy => policy.RequireAuthenticatedUser().RequireAssertion(
                context => RotorMonitor.Api.Extensions.AdminAccess.IsAdmin(context.User)));
        group.MapGet("/work-orders/retention", async (RotorMonitorDbContext db, TimeProvider clock,
            string? status, string? search, int? page, string? cursor, string? processType, CancellationToken cancellationToken) =>
        {
            var selected = (status ?? "ALL").ToUpperInvariant();
            var currentPage = page ?? 1;
            if (currentPage < 1 || selected is not ("ALL" or "ACTIVE" or "WAITING" or "ARCHIVED"))
                return Results.BadRequest(new { error = "Invalid status or page." });
            var query = db.WorkOrderProcessSummaries.Include(x => x.WorkOrderRecord).AsNoTracking();
            if(processType is not null) {
                if(!ProductionProcesses.All.Contains(processType))return Results.BadRequest(new{error="Unsupported process."});
                query=query.Where(x=>x.ProcessType==processType);
            }
            await using var snapshot=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,cancellationToken);
            if (!string.IsNullOrWhiteSpace(search))
                query = query.Where(x => x.WorkOrderRecord!.WorkOrderNumber.Contains(search.Trim()));
            var active = await query.CountAsync(x => x.Status == "ACTIVE", cancellationToken);
            var waiting = await query.CountAsync(x => x.Status == "COMPLETED", cancellationToken);
            var archived = await query.CountAsync(x => x.Status == "ARCHIVED", cancellationToken);
            if (selected != "ALL")
            {
                var databaseStatus = selected == "WAITING" ? "COMPLETED" : selected;
                query = query.Where(x => x.Status == databaseStatus);
            }
            var total = await query.CountAsync(cancellationToken);
            const int pageSize = 20;
            var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
            currentPage = Math.Min(currentPage, totalPages);
            if (!string.IsNullOrWhiteSpace(cursor))
            {
                if (!TryDecodeRetentionCursor(cursor, out var rank, out var sortAt, out var id))
                    return Results.BadRequest(new { error = "Invalid retention cursor." });
                query = query.Where(x =>
                    (x.Status == "ACTIVE" ? 0 : x.Status == "COMPLETED" ? 1 : 2) > rank ||
                    ((x.Status == "ACTIVE" ? 0 : x.Status == "COMPLETED" ? 1 : 2) == rank &&
                     ((x.CompletedAt ?? x.UpdatedAt) < sortAt ||
                      ((x.CompletedAt ?? x.UpdatedAt) == sortAt && x.Id > id))));
            }
            var rows = await query.OrderBy(x => x.Status == "ACTIVE" ? 0 : x.Status == "COMPLETED" ? 1 : 2)
                .ThenByDescending(x => x.CompletedAt ?? x.UpdatedAt).ThenBy(x => x.Id)
                .Skip(string.IsNullOrWhiteSpace(cursor) ? (currentPage - 1) * pageSize : 0).Take(pageSize + 1)
                .Select(x => new
                {
                    x.Id,
                    workOrder = x.WorkOrderRecord!.WorkOrderNumber,
                    model = x.WorkOrderRecord.Model,
                    actualQty = x.CurrentPassQty,
                    legacyTargetQty = x.WorkOrderRecord.TargetQty,
                    x.ProcessType,
                    x.Status,
                    x.CompletedAt,
                    x.PurgeAfter,
                    x.CompletedBy, x.CompletionNote,
                    x.DetailRetentionStartedAt,
                    x.DetailRetentionCompletedAt,
                    x.UpdatedAt,
                    x.CompletionSource
                }).ToListAsync(cancellationToken);
            var hasMore = rows.Count > pageSize;
            if (hasMore) rows.RemoveAt(pageSize);
            var summaryIds = rows.Select(x => x.Id).ToArray();
            var partRows = summaryIds.Length == 0 ? [] : await db.Database.SqlQuery<RetentionPartRow>($"""
                SELECT s."Id" AS "SummaryId",t.part_no AS "PartNo",t.plan_qty AS "TargetQty",
                       COALESCE(p.current_pass_qty,0) AS "ActualQty"
                FROM work_order_process_summaries s
                JOIN work_order_part_targets t ON t.work_order_id=s."WorkOrderRefId"
                LEFT JOIN work_order_part_progress p ON p.work_order_id=s."WorkOrderRefId"
                  AND p.process=s."ProcessType" AND p.part_no=t.part_no
                WHERE s."Id"=ANY({summaryIds}) AND t.plan_qty IS NOT NULL
                ORDER BY s."Id",t.part_no
                """).ToArrayAsync(cancellationToken);
            var compressed = (await db.Database.SqlQuery<long>($"""
                SELECT "Id" AS "Value" FROM work_order_process_summaries
                WHERE "Id"=ANY({summaryIds}) AND archive_chunks IS NOT NULL
                """).ToListAsync(cancellationToken)).ToHashSet();
            var partsBySummary = partRows.GroupBy(x => x.SummaryId).ToDictionary(x => x.Key, x => x.ToArray());
            var items = rows.Select(x =>
            {
                var parts = partsBySummary.GetValueOrDefault(x.Id) ?? [];
                return new
                {
                    x.workOrder, x.model, x.actualQty, compressed = compressed.Contains(x.Id),
                    targetQty = parts.Length == 0 ? x.legacyTargetQty : parts.Sum(p => p.TargetQty),
                    quantitySource = parts.Length == 0 ? "LEGACY" : "LOCAL_PART_TARGETS",
                    parts = parts.Select(p => new { p.PartNo, p.ActualQty, p.TargetQty }),
                    x.ProcessType, x.Status, x.CompletedAt, x.PurgeAfter,
                    x.CompletedBy, x.CompletionNote,
                    x.DetailRetentionStartedAt, x.DetailRetentionCompletedAt, x.CompletionSource
                };
            }).ToList();
            var lastRow = rows.LastOrDefault();
            var nextCursor = hasMore && lastRow is not null
                ? EncodeRetentionCursor(lastRow.Status == "ACTIVE" ? 0 : lastRow.Status == "COMPLETED" ? 1 : 2,
                    lastRow.CompletedAt ?? lastRow.UpdatedAt, lastRow.Id)
                : null;
            return Results.Ok(new { items, total, page = currentPage, pageSize, totalPages, hasMore, nextCursor, active, waiting, archived, serverTime = clock.GetUtcNow() });
        }).WithTags("Work Orders").WithSummary("List all work orders and their retention status");
        group.MapPost("/work-orders", UpsertAsync)
            .WithTags("Work Orders").WithSummary("Create or update a WO and its target");
        group.MapGet("/work-orders/{workOrder}", GetByNumberAsync)
            .WithTags("Work Orders").WithSummary("Get a WO production summary");
        group.MapGet("/work-orders/{workOrder}/archive", ReadArchiveAsync)
            .WithTags("Work Orders").WithSummary("Read one machine page from a compressed work order");
        group.MapGet("/work-orders/{workOrder}/yield", GetYieldAsync)
            .RequireRateLimiting("dashboard")
            .WithTags("Work Orders").WithSummary("Get serial-based yield by production process");
        group.MapGet("/work-orders/{workOrder}/weight-distribution", GetWeightDistributionAsync)
            .RequireRateLimiting("dashboard")
            .WithTags("Work Orders").WithSummary("Yield counts by Gav or Ang for the latest result per serial");
        group.MapGet("/work-orders/{workOrder}/results", GetResultsAsync)
            .WithTags("Work Orders").WithSummary("Get paged result history for a WO");
        return group;
    }

    private sealed record RetentionPartRow(long SummaryId, string PartNo, int TargetQty, int ActualQty);

    private static string EncodeRetentionCursor(int rank, DateTimeOffset at, long id) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{rank}:{at.UtcTicks}:{id}"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryDecodeRetentionCursor(string value, out int rank, out DateTimeOffset at, out long id)
    {
        rank = 0; at = default; id = 0;
        try
        {
            var normalized = value.Replace('-', '+').Replace('_', '/');
            normalized += new string('=', (4 - normalized.Length % 4) % 4);
            var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(normalized)).Split(':');
            return parts.Length == 3 && int.TryParse(parts[0], out rank) && rank is >= 0 and <= 2 &&
                   long.TryParse(parts[1], out var ticks) && long.TryParse(parts[2], out id) &&
                   (at = new DateTimeOffset(ticks, TimeSpan.Zero)) != default;
        }
        catch { return false; }
    }

    private static async Task<IResult> ReadArchiveAsync(string workOrder,string processType,string machineId,
        int page,RotorMonitorDbContext db,CancellationToken ct)
    {
        if (!ProductionProcesses.All.Contains(processType) || page<1) return Results.BadRequest();
        await using var snapshot=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var id=await ProductionArchiveStore.FindAsync(db,workOrder,processType,ct);
        if (id is null) return Results.NotFound();
        var header=await ProductionArchiveStore.ReadAsync<ProductionArchiveStore.Header>(db,id.Value,0,ct);
        if (!header.Machines.TryGetValue(machineId,out var numbers) || page>numbers.Length) return Results.NotFound();
        var items=await ProductionArchiveStore.ReadAsync<ProductionArchiveStore.Item[]>(db,id.Value,numbers[page-1],ct);
        return Results.Ok(new { page, pages=numbers.Length, items=items.Where(i=>i.Machine==machineId)
            .Select(i=>new { values=i.Export(workOrder), attempt=i.Event.GetProperty("AttemptNo"),
                failure=i.Event.GetProperty("FailureMessage"), latest=i.Data[2].ValueKind!=JsonValueKind.Null }) });
    }

    private static IQueryable<SerialLatestResult> LatestForYield(
        RotorMonitorDbContext db, long orderId, string processType, bool singleOperation)
    {
        // Attempt numbers are operation-specific. Compare timestamps across
        // the latest results of each operation, breaking ties by event ID.
        var latest = db.SerialLatestResults.AsNoTracking()
            .Where(x => x.WorkOrderRefId == orderId && x.ProcessType == processType);
        return singleOperation ? latest : latest.Where(x => !latest.Any(other =>
                other.SerialNumber == x.SerialNumber &&
                (other.ProductionResultEvent.ResultAt > x.ProductionResultEvent.ResultAt || (other.ProductionResultEvent.ResultAt == x.ProductionResultEvent.ResultAt &&
                    other.ProductionResultEventId > x.ProductionResultEventId))));
    }

    private static async Task<IResult> GetWeightDistributionAsync(
        string workOrder, string? processType, string? groupBy, RotorMonitorDbContext db, CancellationToken token)
    {
        var byAngle = string.Equals(groupBy, "ang", StringComparison.OrdinalIgnoreCase);
        if (groupBy != null && !byAngle && !string.Equals(groupBy, "gav", StringComparison.OrdinalIgnoreCase))
            return Results.BadRequest(new { error = "groupBy must be gav or ang." });
        processType = ProductionProcesses.Normalize(processType);
        if (!ProductionProcesses.All.Contains(processType))
            return Results.BadRequest(new { error = "Unsupported process." });
        await using var snapshot = db.Database.CurrentTransaction != null ? null : await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, token);
        var orderId = await db.WorkOrders.Where(x => x.WorkOrderNumber == workOrder)
            .Select(x => (long?)x.Id).SingleOrDefaultAsync(token);
        if (orderId is null) return Results.NotFound();

        var summaries = await db.WorkOrderProcessSummaries
            .Where(x => x.WorkOrderRefId == orderId.Value && x.ProcessType == processType &&
                (x.CurrentPassQty > 0 || x.CurrentFailQty > 0 || x.CurrentTestFailQty > 0))
            .Select(x => new { x.Status, x.DetailRetentionStartedAt, x.DetailRetentionCompletedAt })
            .ToListAsync(token);
        if (summaries.Any(x => x.Status == "ARCHIVED") &&
            await ProductionArchiveStore.FindAsync(db,workOrder,processType,token) is long archive)
        {
            var header = await ProductionArchiveStore.ReadAsync<ProductionArchiveStore.Header>(db,archive,0,token);
            return Results.Ok(byAngle ? header.Ang : header.Gav);
        }
        // Never present a partial distribution during batched retention.
        if (summaries.Any(x => x.Status == "ARCHIVED" || x.DetailRetentionStartedAt != null ||
            x.DetailRetentionCompletedAt != null))
            return Results.Ok(new { workOrder, processType, groupBy = byAngle ? "ang" : "gav", state = "ARCHIVED_SERIAL_HISTORY" });

        var latest = LatestForYield(db, orderId.Value, processType, summaries.Count == 1);
        var rows = from pointer in latest
                   join result in db.ProductionResultEvents on pointer.ProductionResultEventId equals result.Id
                   where result.WorkOrderRefId == orderId.Value && result.ProcessType == processType
                   select new { result.Result, Value = byAngle ? result.BalanceDetails!.Ang : result.BalanceDetails!.Gav };
        var counts = await rows.GroupBy(x => x.Value)
            .Select(g => new
            {
                Value = g.Key,
                TotalTest = g.Count(),
                PassQty = g.Sum(x => x.Result == "PASS" ? 1 : 0),
                FailQty = g.Sum(x => x.Result == "FAIL" ? 1 : 0),
                TestFailQty = g.Sum(x => x.Result == "NG" ? 1 : 0)
            }).ToListAsync(token);
        var totalTest = counts.Sum(x => x.TotalTest);
        var groups = counts.OrderBy(x => x.Value == null).ThenBy(x => x.Value)
            .Select(x => byAngle
                ? (object)new { ang = x.Value, x.TotalTest, x.PassQty, x.FailQty, x.TestFailQty }
                : new { gav = x.Value, x.TotalTest, x.PassQty, x.FailQty, x.TestFailQty,
                    distribution = Math.Round(100m * x.TotalTest / totalTest, 2) })
            .ToArray();
        var groupCount = counts.Count(x => x.Value.HasValue);
        return Results.Ok(new
        {
            workOrder, processType, state = totalTest == 0 ? "NO_DATA" : "AVAILABLE",
            groupBy = byAngle ? "ang" : "gav", groupCount, weightGroupCount = byAngle ? (int?)null : groupCount, totalTest,
            passQty = counts.Sum(x => x.PassQty), failQty = counts.Sum(x => x.FailQty),
            testFailQty = counts.Sum(x => x.TestFailQty), groups
        });
    }

    internal static async Task<(JsonElement Yield, JsonElement Gav, JsonElement Ang)> CaptureYieldAsync(
        RotorMonitorDbContext db, string wo, string process, CancellationToken ct)
    {
        static JsonElement Value(IResult result) =>
            JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value, JsonSerializerOptions.Web);
        var yield = Value(await GetYieldAsync(wo,db,ct)).GetProperty("processes").EnumerateArray()
            .Single(x => x.GetProperty("processType").GetString() == process);
        return (yield, Value(await GetWeightDistributionAsync(wo,process,"gav",db,ct)),
            Value(await GetWeightDistributionAsync(wo,process,"ang",db,ct)));
    }

    private static async Task<IResult> GetYieldAsync(
        string workOrder, RotorMonitorDbContext db, CancellationToken cancellationToken)
    {
        await using var snapshot = db.Database.CurrentTransaction != null ? null : await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        var order = await db.WorkOrders.AsNoTracking()
            .Where(x => x.WorkOrderNumber == workOrder)
            .Select(x => new { x.Id, x.Model, x.TargetQty })
            .SingleOrDefaultAsync(cancellationToken);
        if (order is null) return Results.NotFound();

        var summaries = await db.WorkOrderProcessSummaries.Include(x => x.WorkOrderRecord).AsNoTracking()
            .Where(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder &&
                (x.CurrentPassQty > 0 || x.CurrentFailQty > 0 || x.CurrentTestFailQty > 0))
            .Select(x => new { x.ProcessType, x.CurrentPassQty, x.CurrentFailQty, x.CurrentTestFailQty, x.Status,
                x.FirstResultAt, x.LastResultAt })
            .ToListAsync(cancellationToken);

        var processes = new List<WorkOrderYieldProcess>();
        foreach (var processType in ProductionProcesses.All)
        {
            var operations = summaries.Where(x => x.ProcessType == processType).ToArray();
            if (operations.Length == 0)
                processes.Add(new(processType, "NO_DATA"));
            else if (operations.Any(x => x.Status == "ARCHIVED"))
            {
                if (await ProductionArchiveStore.FindAsync(db,workOrder,processType,cancellationToken) is long archive)
                {
                    var header = await ProductionArchiveStore.ReadAsync<ProductionArchiveStore.Header>(db,archive,0,cancellationToken);
                    var saved = header.Yield.Deserialize<WorkOrderYieldProcess>(JsonSerializerOptions.Web)
                        ?? throw new InvalidDataException("Invalid archived yield.");
                    processes.Add(saved with { Compressed = true });
                    continue;
                }
                if (operations.Length == 1)
                {
                    var archived = await db.ProductionDailySummaries.AsNoTracking()
                        .Where(x => x.WorkOrderRecord.WorkOrderNumber == workOrder && x.ProcessType == processType)
                        .GroupBy(x => x.Machine.MachineId)
                        .Select(g => new { MachineId = g.Key, PassQty = g.Sum(x => x.Output) })
                        .ToListAsync(cancellationToken);
                    var machines = await NameYieldMachinesAsync(db, workOrder, processType, archived.Select(x =>
                        new WorkOrderYieldMachine(x.MachineId, x.PassQty)), cancellationToken);
                    processes.Add(WorkOrderYieldProcess.FromCounts(processType,
                        operations[0].CurrentPassQty, operations[0].CurrentFailQty,
                        operations[0].CurrentTestFailQty, order.TargetQty, machines, "PASS_ONLY"));
                    continue;
                }
                processes.Add(new(processType, "ARCHIVED_SERIAL_HISTORY"));
            }
            else
            {
                var selected = LatestForYield(db, order.Id, processType, operations.Length == 1);
                // Join scalar result columns explicitly before grouping. Navigation
                // aggregates otherwise become repeated correlated SQL subqueries.
                var resultRows = from pointer in selected
                    join result in db.ProductionResultEvents.AsNoTracking().Where(x =>
                        x.WorkOrderRefId == order.Id && x.ProcessType == processType)
                        on pointer.ProductionResultEventId equals result.Id
                    select new { result.MachineRefId, result.Result, result.PartNo, result.PartName };
                var totals = resultRows.GroupBy(x => x.MachineRefId)
                    .Select(g => new
                    {
                        MachineRefId = g.Key,
                        PassQty = g.Sum(x => x.Result == "PASS" ? 1 : 0),
                        FailQty = g.Sum(x => x.Result == "FAIL" ? 1 : 0),
                        TestFailQty = g.Sum(x => x.Result == "NG" ? 1 : 0)
                    });
                var counts = await (from total in totals
                    join machine in db.Machines.AsNoTracking() on total.MachineRefId equals machine.Id
                    select new { total.MachineRefId, machine.MachineId, total.PassQty, total.FailQty, total.TestFailQty })
                    .ToListAsync(cancellationToken);
                var machines = await NameYieldMachinesAsync(db, workOrder, processType, counts.Select(x =>
                    new WorkOrderYieldMachine(x.MachineId, x.PassQty, x.FailQty, x.TestFailQty,
                        x.PassQty + x.FailQty + x.TestFailQty)),
                    cancellationToken, includeOpCycleTime: true);
                var partCountRows = await resultRows
                    .Where(x => x.PartNo != null && x.PartNo.Trim() != "")
                    .GroupBy(x => new { PartNo = x.PartNo!.Trim().ToUpper(), x.PartName, x.MachineRefId })
                    .Select(g => new
                    {
                        g.Key.PartNo,
                        g.Key.PartName,
                        g.Key.MachineRefId,
                        PassQty = g.Sum(x => x.Result == "PASS" ? 1 : 0),
                        FailQty = g.Sum(x => x.Result == "FAIL" ? 1 : 0),
                        TestFailQty = g.Sum(x => x.Result == "NG" ? 1 : 0)
                    }).ToListAsync(cancellationToken);
                var partTargets = await db.Database.SqlQuery<WorkOrderYieldPartTarget>($"""
                    SELECT part_no AS "PartNo",plan_qty AS "TargetQty"
                    FROM work_order_part_targets WHERE work_order_id={order.Id}
                    """).ToDictionaryAsync(x => x.PartNo, x => x.TargetQty, StringComparer.OrdinalIgnoreCase,
                        cancellationToken);
                var mesSent = await db.Database.SqlQuery<WorkOrderYieldMesSent>($"""
                    SELECT upper(trim(part)) AS "PartNo",count(DISTINCT result_id)::integer AS "SentQty"
                    FROM mes_delivery_read
                    WHERE wo={workOrder} AND process={processType} AND state='SENT'
                      AND NULLIF(trim(part),'') IS NOT NULL
                    GROUP BY upper(trim(part))
                    """).ToDictionaryAsync(x => x.PartNo, x => x.SentQty, StringComparer.OrdinalIgnoreCase,
                        cancellationToken);
                var mesGroupRows = await db.Database.SqlQuery<WorkOrderYieldMesGroup>($"""
                    SELECT DISTINCT upper(trim(part)) AS "PartNo",destination::jsonb->>'Group' AS "GroupName"
                    FROM mes_delivery_read
                    WHERE wo={workOrder} AND process={processType} AND state='SENT'
                      AND NULLIF(trim(part),'') IS NOT NULL
                      AND destination IS NOT NULL
                      AND NULLIF(trim(destination::jsonb->>'Group'),'') IS NOT NULL
                    ORDER BY "PartNo","GroupName"
                    """).ToArrayAsync(cancellationToken);
                var mesGroups = mesGroupRows.ToLookup(x => x.PartNo, x => x.GroupName,
                    StringComparer.OrdinalIgnoreCase);
                var parts = new List<WorkOrderYieldPart>();
                var machineIds = counts.ToDictionary(x => x.MachineRefId, x => x.MachineId);
                foreach (var partGroup in partCountRows.GroupBy(x => x.PartNo, StringComparer.OrdinalIgnoreCase))
                {
                    var partMachines = partGroup.GroupBy(x => x.MachineRefId).Select(g =>
                        new WorkOrderYieldMachine(machineIds[g.Key], g.Sum(x => x.PassQty),
                            g.Sum(x => x.FailQty), g.Sum(x => x.TestFailQty),
                            g.Sum(x => x.PassQty + x.FailQty + x.TestFailQty)));
                    var namedMachines = await NameYieldMachinesAsync(db, workOrder, processType, partMachines,
                        cancellationToken);
                    var partName = partGroup.Select(x => x.PartName).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                    parts.Add(WorkOrderYieldPart.FromCounts(partGroup.Key, partName,
                        partTargets.GetValueOrDefault(partGroup.Key), mesSent.GetValueOrDefault(partGroup.Key),
                        mesGroups[partGroup.Key].ToArray(), namedMachines));
                }
                processes.Add(WorkOrderYieldProcess.FromCounts(processType,
                    counts.Sum(x => x.PassQty), counts.Sum(x => x.FailQty), counts.Sum(x => x.TestFailQty),
                    order.TargetQty, machines, "FULL", parts.OrderBy(x => x.PartNo).ToArray(),
                    parts.Count > 0 && parts.All(x => x.TargetQty > 0)
                        ? parts.Sum(x => x.TargetQty!.Value)
                        : null));
            }
        }
        var timedProcesses = processes.Select(process => process with
        {
            StartedAt = summaries.Where(x => x.ProcessType == process.ProcessType)
                .Min(x => x.FirstResultAt),
            LatestOutputAt = summaries.Where(x => x.ProcessType == process.ProcessType)
                .Max(x => x.LastResultAt)
        }).ToArray();
        var extensions = new Dictionary<string,List<ProductionExtensionService.Progress>>();
        foreach (var process in ProductionProcesses.All)
            extensions[process] = await ProductionExtensionService.ReadAsync(db, [workOrder], process, cancellationToken);
        return Results.Ok(new { workOrder, order.Model, order.TargetQty, processes = timedProcesses, extensions });
    }

    private static async Task<WorkOrderYieldMachine[]> NameYieldMachinesAsync(
        RotorMonitorDbContext db, string workOrder, string processType,
        IEnumerable<WorkOrderYieldMachine> counts, CancellationToken cancellationToken,
        bool includeOpCycleTime = false)
    {
        var rows = counts.ToArray();
        if (rows.Length == 0) return [];
        var ids = rows.Select(x => x.MachineId).ToArray();
        var names = await db.Machines.AsNoTracking().Where(x => ids.Contains(x.MachineId))
            .ToDictionaryAsync(x => x.MachineId, x => new { x.Id, x.MachineName }, cancellationToken);
        var cycleTimes = includeOpCycleTime
            ? (await OperatorCycleTimes.ReadWorkOrdersAsync(db, names.Keys.ToDictionary(id => id, _ => workOrder),
                processType, cancellationToken)).ToDictionary(x => x.MachineRefId, x => x.ActiveSeconds)
            : new Dictionary<long, double?>();
        var groupRows = await db.WorkOrderGroupMachines.AsNoTracking()
            .Where(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder && x.ProcessType == processType &&
                ids.Contains(x.Machine.MachineId))
            .Select(x => new { MachineId = x.Machine.MachineId, x.GroupName }).ToListAsync(cancellationToken);
        var groups = groupRows.ToLookup(x => x.MachineId, x => x.GroupName);
        return rows.Select(x => x with
            {
                MachineName = names.GetValueOrDefault(x.MachineId)?.MachineName,
                AverageOpCycleTimeSeconds = names.TryGetValue(x.MachineId, out var machine)
                    ? cycleTimes.GetValueOrDefault(machine.Id)
                    : null,
                GroupNames = groups[x.MachineId].Where(name => name != "")
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).ToArray()
            })
            .OrderByDescending(x => x.InputQty ?? x.PassQty)
            .ThenBy(x => x.MachineName).ThenBy(x => x.MachineId).ToArray();
    }

    private sealed record WorkOrderYieldMachine(
        string MachineId, int PassQty, int? FailQty = null, int? TestFailQty = null,
        int? InputQty = null, string? MachineName = null, string[]? GroupNames = null,
        double? AverageOpCycleTimeSeconds = null);

    private sealed record WorkOrderYieldPartTarget(string PartNo, int? TargetQty);
    private sealed record WorkOrderYieldMesSent(string PartNo, int SentQty);
    private sealed record WorkOrderYieldMesGroup(string PartNo, string GroupName);

    private sealed record WorkOrderYieldPart(string PartNo, string? PartName, string TargetState,
        int? TargetQty, int MesSentQty, string[] MesGroups, int InputQty, int PassQty, int FailQty, int TestFailQty,
        decimal YieldPercent, decimal? NgYieldPercent, WorkOrderYieldMachine[] Machines)
    {
        public static WorkOrderYieldPart FromCounts(string partNo, string? partName, int? targetQty, int mesSentQty,
            string[] mesGroups, WorkOrderYieldMachine[] machines)
        {
            var passQty = machines.Sum(x => x.PassQty);
            var failQty = machines.Sum(x => x.FailQty ?? 0);
            var testFailQty = machines.Sum(x => x.TestFailQty ?? 0);
            var inputQty = passQty + failQty + testFailQty;
            return new(partNo, partName, targetQty > 0 ? "AVAILABLE" : "UNAVAILABLE", targetQty, mesSentQty, mesGroups,
                inputQty, passQty, failQty, testFailQty, passQty * 100m / inputQty,
                targetQty > 0 ? (targetQty.Value - failQty) * 100m / targetQty.Value : null, machines);
        }
    }

    private sealed record WorkOrderYieldProcess(string ProcessType, string State,
        int? InputQty = null, int? PassQty = null, int? FailQty = null, int? TestFailQty = null,
        decimal? YieldPercent = null, decimal? NgYieldPercent = null,
        WorkOrderYieldMachine[]? Machines = null, string? MachineData = null,
        DateTimeOffset? StartedAt = null, DateTimeOffset? LatestOutputAt = null,
        WorkOrderYieldPart[]? Parts = null, bool Compressed = false)
    {
        public static WorkOrderYieldProcess FromCounts(string processType, int passQty, int failQty, int testFailQty,
            int targetQty, WorkOrderYieldMachine[] machines, string machineData,
            WorkOrderYieldPart[]? parts = null, int? materialTargetQty = null)
        {
            var inputQty = passQty + failQty + testFailQty;
            return inputQty == 0 ? new(processType, "NO_DATA")
                : new(processType, "AVAILABLE", inputQty, passQty, failQty, testFailQty,
                    passQty * 100m / inputQty,
                    materialTargetQty.HasValue
                        ? (materialTargetQty.Value - failQty) * 100m / materialTargetQty.Value
                        : machineData == "PASS_ONLY" && targetQty > 0
                            ? (targetQty - failQty) * 100m / targetQty
                            : null,
                    machines, machineData, Parts: parts);
        }
    }

    private static async Task<IResult> UpsertAsync([FromBody] UpsertWorkOrderRequest request,
        WorkOrderService service, CancellationToken cancellationToken)
    {
        var error = WorkOrderService.Validate(request);
        if (error is not null) return Results.BadRequest(new { error });
        return Results.Ok(await service.UpsertAsync(request, cancellationToken));
    }

    private static async Task<IResult> GetByNumberAsync(string workOrder, WorkOrderService service,
        CancellationToken cancellationToken)
    {
        var result = await service.GetByNumberAsync(workOrder, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> GetResultsAsync(
        string workOrder,
        [AsParameters] ResultQueryParameters parameters,
        HttpRequest request,
        ResultQueryService service,
        CancellationToken cancellationToken)
    {
        var error = ResultQueryService.Validate(parameters, request.Query);
        return error is null
            ? Results.Ok(await service.GetByWorkOrderAsync(workOrder, parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }
}
