using Microsoft.AspNetCore.Mvc;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Endpoints;

public static class WorkOrderEndpoints
{
    public static RouteGroupBuilder MapWorkOrderEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/work-orders/retention", async (RotorMonitorDbContext db, TimeProvider clock,
            string? status, string? search, int? page, string? processType, CancellationToken cancellationToken) =>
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
            var items = await query.OrderBy(x => x.Status == "ACTIVE" ? 0 : x.Status == "COMPLETED" ? 1 : 2)
                .ThenByDescending(x => x.CompletedAt ?? x.UpdatedAt).ThenBy(x => x.Id)
                .Skip((currentPage - 1) * pageSize).Take(pageSize)
                .Select(x => new
                {
                    workOrder = x.WorkOrderRecord!.WorkOrderNumber,
                    model = db.WorkOrders.Where(w => w.WorkOrderNumber == x.WorkOrderRecord!.WorkOrderNumber)
                        .Select(w => w.Model).FirstOrDefault(),
                    actualQty = x.MesPassQty,
                    quantitySource = x.MesPassQty != null ? "MES" : "PENDING",
                    targetQty = db.WorkOrders.Where(w => w.WorkOrderNumber == x.WorkOrderRecord!.WorkOrderNumber)
                        .Select(w => w.TargetQty).FirstOrDefault(),
                    x.ProcessType,
                    x.OperationCode,
                    x.Status,
                    x.CompletedAt,
                    x.PurgeAfter,
                    x.DetailRetentionStartedAt,
                    x.DetailRetentionCompletedAt,
                    x.CompletionSource
                }).ToListAsync(cancellationToken);
            return Results.Ok(new { items, total, page = currentPage, pageSize, totalPages, active, waiting, archived, serverTime = clock.GetUtcNow() });
        }).WithTags("Work Orders").WithSummary("List all work orders and their retention status");
        group.MapPost("/work-orders", UpsertAsync)
            .WithTags("Work Orders").WithSummary("Create or update a WO and its target");
        group.MapGet("/work-orders/{workOrder}", GetByNumberAsync)
            .WithTags("Work Orders").WithSummary("Get a WO production summary");
        group.MapGet("/work-orders/{workOrder}/yield", GetYieldAsync)
            .RequireRateLimiting("dashboard")
            .WithTags("Work Orders").WithSummary("Get serial-based yield by production process");
        group.MapGet("/work-orders/{workOrder}/results", GetResultsAsync)
            .WithTags("Work Orders").WithSummary("Get paged result history for a WO");
        return group;
    }

    private static async Task<IResult> GetYieldAsync(
        string workOrder, RotorMonitorDbContext db, CancellationToken cancellationToken)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(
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
        var mesGroups = await db.WorkOrderGroups.Include(x => x.WorkOrderRecord).AsNoTracking()
            .Where(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder && x.GroupName != "")
            .OrderBy(x => x.ProcessType).ThenBy(x => x.GroupName)
            .Select(x => new WorkOrderYieldMesGroup(
                x.ProcessType, x.GroupName, x.MesPassQty, x.MesSyncedAt, x.MesSyncError))
            .ToListAsync(cancellationToken);

        var processes = new List<WorkOrderYieldProcess>();
        foreach (var processType in ProductionProcesses.All)
        {
            var operations = summaries.Where(x => x.ProcessType == processType).ToArray();
            if (operations.Length == 0)
                processes.Add(new(processType, "NO_DATA"));
            else if (operations.Any(x => x.Status == "ARCHIVED"))
            {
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
                // Attempt numbers are operation-specific. Compare timestamps across
                // the latest results of each operation, breaking ties by event ID.
                var latest = db.SerialLatestResults.AsNoTracking()
                    .Where(x => x.WorkOrderRefId == order.Id && x.ProcessType == processType);
                var selected = operations.Length == 1 ? latest : latest.Where(x => !latest.Any(other =>
                        other.SerialNumber == x.SerialNumber &&
                        (other.ProductionResultEvent.ResultAt > x.ProductionResultEvent.ResultAt || (other.ProductionResultEvent.ResultAt == x.ProductionResultEvent.ResultAt &&
                            other.ProductionResultEventId > x.ProductionResultEventId))));
                // Join scalar result columns explicitly before grouping. Navigation
                // aggregates otherwise become repeated correlated SQL subqueries.
                var resultRows = from pointer in selected
                    join result in db.ProductionResultEvents.AsNoTracking().Where(x =>
                        x.WorkOrderRefId == order.Id && x.ProcessType == processType)
                        on pointer.ProductionResultEventId equals result.Id
                    select new { result.MachineRefId, result.Result };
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
                    select new { machine.MachineId, total.PassQty, total.FailQty, total.TestFailQty })
                    .ToListAsync(cancellationToken);
                var machines = await NameYieldMachinesAsync(db, workOrder, processType, counts.Select(x =>
                    new WorkOrderYieldMachine(x.MachineId, x.PassQty, x.FailQty, x.TestFailQty,
                        x.PassQty + x.FailQty + x.TestFailQty)),
                    cancellationToken);
                processes.Add(WorkOrderYieldProcess.FromCounts(processType,
                    counts.Sum(x => x.PassQty), counts.Sum(x => x.FailQty), counts.Sum(x => x.TestFailQty),
                    order.TargetQty, machines, "FULL"));
            }
        }
        var timedProcesses = processes.Select(process => process with
        {
            StartedAt = summaries.Where(x => x.ProcessType == process.ProcessType)
                .Min(x => x.FirstResultAt),
            LatestOutputAt = summaries.Where(x => x.ProcessType == process.ProcessType)
                .Max(x => x.LastResultAt),
            MesGroups = mesGroups.Where(x => x.ProcessType == process.ProcessType).ToArray()
        }).ToArray();
        return Results.Ok(new { workOrder, order.Model, order.TargetQty, processes = timedProcesses });
    }

    private static async Task<WorkOrderYieldMachine[]> NameYieldMachinesAsync(
        RotorMonitorDbContext db, string workOrder, string processType,
        IEnumerable<WorkOrderYieldMachine> counts, CancellationToken cancellationToken)
    {
        var rows = counts.ToArray();
        var ids = rows.Select(x => x.MachineId).ToArray();
        var names = await db.Machines.AsNoTracking().Where(x => ids.Contains(x.MachineId))
            .ToDictionaryAsync(x => x.MachineId, x => x.MachineName, cancellationToken);
        var groupRows = await db.WorkOrderGroupMachines.AsNoTracking()
            .Where(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder && x.ProcessType == processType &&
                ids.Contains(x.Machine.MachineId))
            .Select(x => new { MachineId = x.Machine.MachineId, x.GroupName }).ToListAsync(cancellationToken);
        var groups = groupRows.ToLookup(x => x.MachineId, x => x.GroupName);
        return rows.Select(x => x with
            {
                MachineName = names.GetValueOrDefault(x.MachineId),
                GroupNames = groups[x.MachineId].Where(name => name != "")
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).ToArray()
            })
            .OrderByDescending(x => x.InputQty ?? x.PassQty)
            .ThenBy(x => x.MachineName).ThenBy(x => x.MachineId).ToArray();
    }

    private sealed record WorkOrderYieldMachine(
        string MachineId, int PassQty, int? FailQty = null, int? TestFailQty = null,
        int? InputQty = null, string? MachineName = null, string[]? GroupNames = null);

    private sealed record WorkOrderYieldMesGroup(
        string ProcessType, string GroupName, int? MesPassQty, DateTimeOffset? MesSyncedAt,
        string? MesSyncError);

    private sealed record WorkOrderYieldProcess(string ProcessType, string State,
        int? InputQty = null, int? PassQty = null, int? FailQty = null, int? TestFailQty = null,
        decimal? YieldPercent = null, decimal? NgYieldPercent = null,
        WorkOrderYieldMachine[]? Machines = null, string? MachineData = null,
        DateTimeOffset? StartedAt = null, DateTimeOffset? LatestOutputAt = null,
        WorkOrderYieldMesGroup[]? MesGroups = null)
    {
        public static WorkOrderYieldProcess FromCounts(string processType, int passQty, int failQty, int testFailQty,
            int targetQty, WorkOrderYieldMachine[] machines, string machineData)
        {
            var inputQty = passQty + failQty + testFailQty;
            return inputQty == 0 ? new(processType, "NO_DATA")
                : new(processType, "AVAILABLE", inputQty, passQty, failQty, testFailQty,
                    passQty * 100m / inputQty,
                    targetQty > 0 ? (targetQty - failQty) * 100m / targetQty : null,
                    machines, machineData);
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
        ResultQueryService service,
        CancellationToken cancellationToken)
    {
        var error = ResultQueryService.Validate(parameters);
        return error is null
            ? Results.Ok(await service.GetByWorkOrderAsync(workOrder, parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }
}
