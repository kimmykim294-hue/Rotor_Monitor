using RotorMonitor.Api.Monitoring.Services;


namespace RotorMonitor.Api.Endpoints;

public static class OperatorPerformanceEndpoints
{
    public static RouteGroupBuilder MapOperatorPerformanceEndpoints(this RouteGroupBuilder root)
    {
        var group = root.MapGroup("/operator-performance").WithTags("Operator Performance");
        group.MapRankingHistory();
        group.MapGet("/leaderboard", GetLeaderboardAsync)
            .WithSummary("Rank operators by latest accepted PASS output");
        group.MapGet("/operators/{operatorId}", GetOperatorAsync)
            .WithSummary("Get one operator's work-order contribution");
        group.MapGet("/work-orders/{workOrder}/operators", GetWorkOrderOperatorsAsync)
            .WithSummary("Get all operator contributions for a work order");
        group.MapGet("/machines/{machineId}/hourly", GetMachineHourlyAsync)
            .WithSummary("Get hourly operator contribution for a machine");
        return root;
    }

    private static async Task<IResult> GetLeaderboardAsync(OperatorPerformanceService service,
        DateTimeOffset from, DateTimeOffset to, string? processType, int? limit, CancellationToken token) =>
        await ExecuteAsync(async period => Results.Ok(await service.GetLeaderboardAsync(period, limit ?? 10, token)),
            service, from, to, processType);

    private static async Task<IResult> GetOperatorAsync(string operatorId, OperatorPerformanceService service,
        DateTimeOffset from, DateTimeOffset to, string? processType, int? page, int? pageSize,
        CancellationToken token) => await ExecuteAsync(async period =>
        {
            var result = await service.GetOperatorAsync(operatorId, period, page ?? 1, pageSize ?? 20, token);
            return result is null ? Results.NotFound(new { error = "No operator production was found in this period." }) : Results.Ok(result);
        }, service, from, to, processType);

    private static async Task<IResult> GetWorkOrderOperatorsAsync(string workOrder,
        OperatorPerformanceService service, DateTimeOffset from, DateTimeOffset to, string? processType,
        CancellationToken token) => await ExecuteAsync(async period =>
        {
            var result = await service.GetWorkOrderOperatorsAsync(workOrder, period, token);
            return result is null ? Results.NotFound(new { error = "No work-order production was found in this period." }) : Results.Ok(result);
        }, service, from, to, processType);

    private static async Task<IResult> GetMachineHourlyAsync(string machineId,
        OperatorPerformanceService service, DateTimeOffset from, DateTimeOffset to, string? processType,
        CancellationToken token) => await ExecuteAsync(async period =>
        {
            var result = await service.GetMachineHourlyAsync(machineId, period, token);
            return result is null ? Results.NotFound(new { error = "No machine production was found in this period." }) : Results.Ok(result);
        }, service, from, to, processType);

    private static async Task<IResult> ExecuteAsync(Func<OperatorPerformancePeriod, Task<IResult>> action,
        OperatorPerformanceService service, DateTimeOffset from, DateTimeOffset to, string? processType)
    {
        try { return await action(service.ValidatePeriod(from, to, processType)); }
        catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
    }
}
