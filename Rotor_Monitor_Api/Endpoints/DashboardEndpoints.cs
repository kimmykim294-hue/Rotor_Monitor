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
        group.MapGet("/dashboard/work-orders", GetWorkOrdersAsync).RequireRateLimiting("dashboard")
            .WithTags("Dashboard").WithSummary("Get active work orders grouped with their machines");
        group.MapGet("/dashboard/production-output", GetProductionOutputAsync).RequireRateLimiting("dashboard")
            .WithTags("Dashboard").WithSummary("Get production output chart grouped by hour or day");
        return group;
    }

    private static async Task<IResult> GetOverviewAsync(
        [FromQuery] int? days,
        [FromQuery] string? processType,
        OverviewSubscriptions subscriptions,
        DashboardQueryService service,
        CancellationToken cancellationToken) =>
        days is not null and not (1 or 7 or 30)
            ? Results.BadRequest(new { error = "days must be 1, 7, or 30." })
            : Results.Ok(processType is null
                ? subscriptions.Latest(days ?? 1)?.Data ?? await service.GetOverviewAsync(cancellationToken, days ?? 1)
                : await service.GetOverviewAsync(cancellationToken, days ?? 1, processType));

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
