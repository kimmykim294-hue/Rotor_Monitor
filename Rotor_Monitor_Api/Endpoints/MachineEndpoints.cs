using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Services;
using RotorMonitor.Api.Extensions;

namespace RotorMonitor.Api.Endpoints;

public static class MachineEndpoints
{
    public sealed record UpdateLocationRequest(string? Location);

    public static RouteGroupBuilder MapMachineEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/machines/{machineId}/process-history", async (string machineId, int? page,
            RotorMonitor.Api.Data.RotorMonitorDbContext db, CancellationToken cancellationToken) =>
        {
            var currentPage = page ?? 1;
            if (currentPage < 1) return Results.BadRequest(new { error = "page must be positive." });
            var query = from change in db.MachineProcessChanges.AsNoTracking()
                join machine in db.Machines.AsNoTracking() on change.MachineRefId equals machine.Id
                where machine.MachineId == machineId
                select new
                {
                    change.Id,
                    change.MachineRefId,
                    machine.MachineId,
                    change.PreviousProcessType,
                    change.ProcessType,
                    change.ChangedAt
                };
            var total = await query.CountAsync(cancellationToken);
            var items = await query.OrderByDescending(x => x.ChangedAt).ThenByDescending(x => x.Id)
                .Skip((currentPage - 1) * 20).Take(20).ToListAsync(cancellationToken);
            return Results.Ok(new { total, page = currentPage, totalPages = (int)Math.Ceiling(total / 20d), items });
        }).WithTags("Machines");
        group.MapGet("/machines/{machineId}/status-statistics", async (string machineId, string status, int? days, string? processType,
            RotorMonitor.Api.Data.RotorMonitorDbContext db, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var range = days ?? 1;
            if (range is not (1 or 7 or 30)) return Results.BadRequest(new { error = "days must be 1, 7, or 30." });
            if (!RotorMonitor.Api.Domain.MachineStatus.TryNormalize(status, out var normalized) || !StatusStatistics.IsTracked(normalized))
                return Results.BadRequest(new { error = "status must be CALCULATE, ALARM, or MAINTENANCE." });
            if (processType is not null && !RotorMonitor.Api.Domain.ProductionProcesses.All.Contains(RotorMonitor.Api.Domain.ProductionProcesses.Normalize(processType)))
                return Results.BadRequest(new { error = "Unsupported processType." });
            var data = await StatusStatistics.ReadAsync(db, clock, machineId, normalized, range, cancellationToken, processType);
            return data is null ? Results.NotFound() : Results.Ok(data);
        }).WithTags("Machines").WithSummary("Get status episode counts by Bangkok hour or day");
        group.MapGet("/machines/{machineId}/calibration-statistics", async (string machineId, int? days,
            RotorMonitor.Api.Data.RotorMonitorDbContext db, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var range = days ?? 1;
            if (range is not (1 or 7 or 30)) return Results.BadRequest(new { error = "days must be 1, 7, or 30." });
            var data = await CalibrationStatistics.ReadAsync(db, clock, machineId, range, cancellationToken);
            return data is null ? Results.NotFound() : Results.Ok(data);
        }).WithTags("Machines").WithSummary("Get CALCULATE request counts by Bangkok hour or day");
        group.MapPut("/machines/{machineId}/location", async (string machineId,
            UpdateLocationRequest request, RotorMonitor.Api.Data.RotorMonitorDbContext db,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            if (request.Location?.Length > 300)
                return Results.BadRequest(new { error = "Location must not exceed 300 characters." });
            var location = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim();
            var updated = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ExecuteUpdateAsync(
                db.Machines.Where(machine => machine.MachineId == machineId),
                setters => setters.SetProperty(machine => machine.Location, location)
                    .SetProperty(machine => machine.UpdatedAt, clock.GetUtcNow()), cancellationToken);
            return updated == 0 ? Results.NotFound() : Results.Ok(new { machineId, location });
        }).RequireAuthorization(PermissionCatalog.EditMachineLocation).WithTags("Machines")
            .WithSummary("Update a machine's location (Admin or Rotor_Admin)");
        group.MapPost("/machines/heartbeat", RecordHeartbeatAsync)
            .AllowAnonymous()
            .AddEndpointFilter<OptionalBearerEndpointFilter>()
            .RequireRateLimiting("ingestion")
            .WithTags("Machines").WithSummary("Record a machine heartbeat and live status");
        group.MapGet("/machines", GetAllAsync)
            .WithTags("Machines").WithSummary("Get all automatically registered machines");
        group.MapGet("/machines/{machineId}", GetByIdAsync)
            .WithTags("Machines").WithSummary("Get a registered machine and its latest state");
        group.MapGet("/machines/{machineId}/summary", GetSummaryAsync)
            .WithTags("Machines").WithSummary("Get dashboard summary for a machine");
        group.MapGet("/machines/{machineId}/dashboard", GetDashboardAsync)
            .WithTags("Machines").WithSummary("Get complete machine dashboard data and chart buckets");
        group.MapGet("/machines/{machineId}/parameter-trend", GetParameterTrendAsync)
            .WithTags("Machines").WithSummary("Get an aggregated measurement trend for a machine");
        group.MapGet("/machines/{machineId}/results", GetResultsAsync)
            .WithTags("Machines").WithSummary("Get paged result history for a machine");
        group.MapGet("/machines/{machineId}/production-history", GetProductionHistoryAsync)
            .WithTags("Machines").WithSummary("Get work order and operator history for a machine");
        group.MapGet("/machines/{machineId}/activity-timeline", GetActivityTimelineAsync)
            .WithTags("Machines").WithSummary("Get result-derived work order and operator timeline");
        return group;
    }

    private static async Task<IResult> GetSummaryAsync(
        string machineId,
        [AsParameters] DashboardRangeParameters parameters,
        DashboardQueryService service,
        CancellationToken cancellationToken)
    {
        var error = DashboardQueryService.ValidateRange(parameters);
        if (error is not null) return Results.BadRequest(new { error });
        var result = await service.GetMachineSummaryAsync(machineId, parameters, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> GetDashboardAsync(
        string machineId,
        [AsParameters] DashboardRangeParameters parameters,
        DashboardQueryService service,
        CancellationToken cancellationToken)
    {
        var error = DashboardQueryService.ValidateRange(parameters);
        if (error is not null) return Results.BadRequest(new { error });
        var result = await service.GetMachineDashboardAsync(machineId, parameters, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> GetParameterTrendAsync(
        string machineId,
        [AsParameters] ParameterTrendParameters parameters,
        DashboardQueryService service,
        CancellationToken cancellationToken)
    {
        var error = service.ValidateParameterTrend(parameters);
        return error is null
            ? Results.Ok(await service.GetParameterTrendAsync(machineId, parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }

    private static async Task<IResult> GetAllAsync(
        MachineService service, CancellationToken cancellationToken) =>
        Results.Ok(await service.GetAllAsync(cancellationToken));

    private static async Task<IResult> GetByIdAsync(string machineId,
        MachineService service, CancellationToken cancellationToken)
    {
        var result = await service.GetByIdAsync(machineId, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> RecordHeartbeatAsync([FromBody] HeartbeatRequest request,
        MachineService service, CancellationToken cancellationToken)
    {
        var error = MachineService.Validate(request);
        if (error is not null) return Results.BadRequest(new { error });
        return Results.Ok(await service.RecordHeartbeatAsync(request, cancellationToken));
    }

    private static async Task<IResult> GetResultsAsync(
        string machineId,
        [AsParameters] ResultQueryParameters parameters,
        ResultQueryService service,
        CancellationToken cancellationToken)
    {
        var error = ResultQueryService.Validate(parameters);
        return error is null
            ? Results.Ok(await service.GetByMachineAsync(machineId, parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }

    private static async Task<IResult> GetProductionHistoryAsync(
        string machineId,
        [AsParameters] ProductionRunQueryParameters parameters,
        MachineProductionHistoryService service,
        CancellationToken cancellationToken)
    {
        var error = MachineProductionHistoryService.Validate(parameters);
        return error is null
            ? Results.Ok(await service.GetAsync(machineId, parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }

    private static async Task<IResult> GetActivityTimelineAsync(
        string machineId,
        [AsParameters] MachineActivityQueryParameters parameters,
        MachineActivityTimelineService service,
        CancellationToken cancellationToken)
    {
        var error = MachineActivityTimelineService.Validate(parameters);
        return error is null
            ? Results.Ok(await service.GetAsync(machineId, parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }
}
