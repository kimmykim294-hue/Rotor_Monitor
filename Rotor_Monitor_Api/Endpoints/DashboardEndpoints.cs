using RotorMonitor.Api.Monitoring.Services;
using Microsoft.AspNetCore.Mvc;
using RotorMonitor.Api.Contracts;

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
        group.MapGet("/dashboard/open-orders", GetOpenOrdersAsync).RequireRateLimiting("dashboard").WithTags("Dashboard");
        group.MapGet("/dashboard/work-orders", GetWorkOrdersAsync).RequireRateLimiting("dashboard")
            .WithTags("Dashboard").WithSummary("Get active work orders grouped with their machines");
        group.MapGet("/dashboard/production-output", GetProductionOutputAsync).RequireRateLimiting("dashboard")
            .WithTags("Dashboard").WithSummary("Get production output chart grouped by hour or day");
        group.MapGet("/dashboard/machine-durations", GetMachineDurationsAsync).RequireRateLimiting("dashboard").WithTags("Dashboard");
        return group;
    }

    private static async Task<IResult> GetOpenOrdersAsync(string processType, string? status, string? search,
        int? page, string? workOrder, DashboardQueryService service, CancellationToken token)
    {
        if (!Domain.ProductionProcesses.All.Contains(processType) || page is < 1 or > 100000 ||
            status is not (null or "all" or "running" or "idle" or "offline") ||
            search?.Length > 100 || workOrder?.Length > 100)
            return Results.BadRequest(new { error = "Invalid open order filters." });
        return Results.Ok(await service.GetOpenOrdersAsync(processType, status ?? "all", search, page ?? 1, workOrder, token));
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
        [FromQuery] DateOnly? date,
        [FromQuery] string? processType,
        OverviewSubscriptions subscriptions,
        DashboardQueryService service,
        CancellationToken cancellationToken)
    {
        var process=RotorMonitor.Api.Domain.ProductionProcesses.Normalize(processType);
        if(days is not null and not (1 or 7 or 30) || !RotorMonitor.Api.Domain.ProductionProcesses.All.Contains(process))
            return Results.BadRequest(new{error="Unsupported overview process or period."});
        if (date is { } selectedDate)
        {
            try { return Results.Ok(await service.GetOverviewAsync(cancellationToken, 1, process, selectedDate)); }
            catch (ArgumentOutOfRangeException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }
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
