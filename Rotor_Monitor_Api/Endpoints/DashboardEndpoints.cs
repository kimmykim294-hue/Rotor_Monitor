using Microsoft.AspNetCore.Mvc;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Services;
using RotorMonitor.Api.Realtime;

namespace RotorMonitor.Api.Endpoints;

public static class DashboardEndpoints
{
    public static RouteGroupBuilder MapDashboardEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/dashboard/overview", GetOverviewAsync).RequireRateLimiting("dashboard")
            .WithTags("Dashboard").WithSummary("Get the complete Active Balance overview page model");
        group.MapGet("/dashboard/machines", GetMachinesAsync).RequireRateLimiting("dashboard")
            .WithTags("Dashboard").WithSummary("Get machine dashboard cards and production metrics");
        group.MapPost("/dashboard/work-orders/{workOrder}/sync-mes", async (string workOrder, MesProductionSyncService service, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(workOrder) || workOrder.Length > 100) return Results.BadRequest(new { error = "Invalid work order." });
            var synced = await service.SyncWorkOrderAsync(workOrder.Trim(), ct);
            return Results.Ok(new { attempted = synced > 0 });
        }).RequireRateLimiting("dashboard").WithTags("Dashboard");
        group.MapGet("/dashboard/work-orders", GetWorkOrdersAsync).RequireRateLimiting("dashboard")
            .WithTags("Dashboard").WithSummary("Get active work orders grouped with their machines");
        group.MapGet("/dashboard/production-output", GetProductionOutputAsync).RequireRateLimiting("dashboard")
            .WithTags("Dashboard").WithSummary("Get production output chart grouped by hour or day");
        group.MapGet("/dashboard/machine-durations", GetMachineDurationsAsync).RequireRateLimiting("dashboard").WithTags("Dashboard");
        return group;
    }

    private static async Task<IResult> GetMachineDurationsAsync(
        [FromQuery] int days, [FromQuery] int page, [FromQuery] string view,
        [FromQuery] string processType, RotorMonitor.Api.Data.RotorMonitorDbContext db,
        TimeProvider clock, Microsoft.Extensions.Caching.Memory.IMemoryCache cache, CancellationToken ct)
    {
        if (days is not (1 or 7 or 30) || page < 1 || page > 100000 ||
            view is not ("attention" or "availability" or "latest" or "name") ||
            !RotorMonitor.Api.Domain.ProductionProcesses.All.Contains(processType))
            return Results.BadRequest(new { error = "Invalid duration filters." });
        return Results.Ok(await MachineStatusDurations.CachedPageAsync(db, cache, processType, days, page, view, clock, ct));
    }

    private static async Task<IResult> GetOverviewAsync(
        [FromQuery] int? days,
        [FromQuery] string? processType,
        OverviewSubscriptions subscriptions,
        DashboardQueryService service,
        CancellationToken cancellationToken)
    {
        var process=RotorMonitor.Api.Domain.ProductionProcesses.Normalize(processType);
        if(days is not null and not (1 or 7 or 30) || !RotorMonitor.Api.Domain.ProductionProcesses.All.Contains(process))
            return Results.BadRequest(new{error="Unsupported overview process or period."});
        return Results.Ok(subscriptions.Latest(days??1,process)?.Data ??
            await service.GetOverviewAsync(cancellationToken,days??1,process));
    }

    private static async Task<IResult> GetMachinesAsync(
        [AsParameters] MachineDashboardQueryParameters parameters,
        DashboardQueryService service,
        CancellationToken cancellationToken)
    {
        var error = DashboardQueryService.ValidateMachines(parameters);
        return error is null
            ? Results.Ok(await service.GetMachinesAsync(parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }

    private static async Task<IResult> GetProductionOutputAsync(
        [AsParameters] ProductionOutputParameters parameters,
        DashboardQueryService service,
        CancellationToken cancellationToken)
    {
        var error = DashboardQueryService.ValidateOutput(parameters);
        return error is null
            ? Results.Ok(await service.GetProductionOutputAsync(parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }

    private static async Task<IResult> GetWorkOrdersAsync(
        [AsParameters] WorkOrderDashboardQueryParameters parameters,
        DashboardQueryService service,
        CancellationToken cancellationToken)
    {
        var error = DashboardQueryService.ValidateWorkOrders(parameters);
        return error is null
            ? Results.Ok(await service.GetWorkOrdersAsync(parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }
}
