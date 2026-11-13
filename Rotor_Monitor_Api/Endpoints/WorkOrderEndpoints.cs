using Microsoft.AspNetCore.Mvc;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Extensions;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Realtime;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using System.Security.Claims;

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
            var query = db.WorkOrderProcessSummaries.AsNoTracking();
            if(processType is not null) {
                if(!ProductionProcesses.All.Contains(processType))return Results.BadRequest(new{error="Unsupported process."});
                query=query.Where(x=>x.ProcessType==processType);
            }
            await using var snapshot=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,cancellationToken);
            if (!string.IsNullOrWhiteSpace(search))
                query = query.Where(x => x.WorkOrder.Contains(search.Trim()));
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
                    workOrder = x.WorkOrder,
                    model = db.WorkOrders.Where(w => w.WorkOrderNumber == x.WorkOrder)
                        .Select(w => w.Model).FirstOrDefault(),
                    actualQty = x.MesPassQty,
                    quantitySource = x.MesPassQty != null ? "MES" : "PENDING",
                    targetQty = db.WorkOrders.Where(w => w.WorkOrderNumber == x.WorkOrder)
                        .Select(w => w.TargetQty).FirstOrDefault(),
                    x.ProcessType,
                    x.OperationCode,
                    x.Status,
                    x.CompletedAt,
                    x.PurgeAfter,
                    x.CompletionSource
                }).ToListAsync(cancellationToken);
            return Results.Ok(new { items, total, page = currentPage, pageSize, totalPages, active, waiting, archived, serverTime = clock.GetUtcNow() });
        }).WithTags("Work Orders").WithSummary("List all work orders and their retention status");
        group.MapPost("/work-orders", UpsertAsync)
            .WithTags("Work Orders").WithSummary("Create or update a WO and its target");
        group.MapPost("/work-orders/{workOrder}/complete-process", CompleteProcessAsync)
            .RequireAuthorization(PermissionCatalog.CloseWorkOrderProcess)
            .WithTags("Work Orders").WithSummary("Manually complete one WO process and begin retention");
        group.MapGet("/work-orders/{workOrder}", GetByNumberAsync)
            .WithTags("Work Orders").WithSummary("Get a WO production summary");
        group.MapGet("/work-orders/{workOrder}/summary", GetSummaryAsync)
            .WithTags("Work Orders").WithSummary("Get detailed dashboard summary for a WO");
        group.MapGet("/work-orders/{workOrder}/results", GetResultsAsync)
            .WithTags("Work Orders").WithSummary("Get paged result history for a WO");
        return group;
    }

    private static async Task<IResult> CompleteProcessAsync(
        string workOrder,
        [FromBody] CompleteWorkOrderProcessRequest request,
        ClaimsPrincipal user,
        RotorMonitorDbContext db,
        TimeProvider clock,
        IOptions<RetentionOptions> retentionOptions,
        IHubContext<DashboardHub> dashboardHub,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (!ProductionProcesses.All.Contains(ProductionProcesses.Normalize(request.ProcessType)) ||
            string.IsNullOrWhiteSpace(request.OperationCode))
            return Results.BadRequest(new { error = "A valid processType and operationCode are required." });
        var note = request.Note?.Trim();
        if (string.IsNullOrWhiteSpace(note) || note.Length is < 8 or > 1000)
            return Results.BadRequest(new { error = "A reason of 8–1000 characters is required." });
        var actor = UserIdentity.Actor(user);
        if (string.IsNullOrWhiteSpace(actor)) return Results.Forbid();

        var processType = ProductionProcesses.Normalize(request.ProcessType);
        var operationCode = request.OperationCode.Trim();
        var now = clock.GetUtcNow();
        var purgeAfter = now.AddDays(retentionOptions.Value.CompletedWorkOrderDays);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await ProductionConcurrency.LockWorkOrderAsync(db, workOrder, cancellationToken);
        var changed = await db.WorkOrderProcessSummaries.Where(x =>
                x.WorkOrder == workOrder && x.ProcessType == processType &&
                x.OperationCode == operationCode && x.Status == "ACTIVE" &&
                x.UpdatedAt == request.ExpectedUpdatedAt)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "COMPLETED")
                .SetProperty(x => x.CompletedAt, now)
                .SetProperty(x => x.PurgeAfter, purgeAfter)
                .SetProperty(x => x.CompletionSource, "MANUAL")
                .SetProperty(x => x.CompletedBy, actor)
                .SetProperty(x => x.CompletionNote, note)
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);
        if (changed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Results.Conflict(new { error = "This process changed or was already closed. Refresh before trying again." });
        }
        if (processType == ProductionProcesses.ActiveBalance)
            await db.WorkOrders.Where(x => x.WorkOrderNumber == workOrder && x.Status == "ACTIVE")
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, "COMPLETED")
                    .SetProperty(x => x.CompletedAt, now)
                    .SetProperty(x => x.PurgeAfter, purgeAfter)
                    .SetProperty(x => x.UpdatedAt, now), cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        loggerFactory.CreateLogger("ManualWorkOrderCompletion").LogWarning(
            "WO {WorkOrder} process {ProcessType}/{OperationCode} manually completed by {Actor}. Reason: {Reason}",
            workOrder, processType, operationCode, actor, note);
        try
        {
            await dashboardHub.Clients.Group(DashboardHub.ProductionEventsGroup).SendAsync("WorkOrderCompleted", new
            {
                workOrder,
                processType,
                operationCode,
                completedAt = now,
                purgeAfter,
                completionSource = "MANUAL",
                completedBy = actor
            }, CancellationToken.None);
        }
        catch { /* Completion is committed; clients can refresh manually. */ }
        return Results.Ok(new { workOrder, processType, operationCode, status = "COMPLETED", completedAt = now, purgeAfter });
    }

    private static async Task<IResult> GetSummaryAsync(
        string workOrder,
        [FromQuery] string? processType,
        DashboardQueryService service,
        CancellationToken cancellationToken)
    {
        var result = await service.GetWorkOrderSummaryAsync(workOrder, processType, cancellationToken);
        return result is null
            ? Results.Ok(new { found = false, workOrder, processType = ProductionProcesses.Normalize(processType), reason = "NO_PRODUCTION_DATA" })
            : Results.Ok(result);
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
