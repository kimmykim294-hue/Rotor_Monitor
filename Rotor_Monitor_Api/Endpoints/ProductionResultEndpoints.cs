using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Planning.Services;
using RotorMonitor.Api.Production.Services;
using Microsoft.AspNetCore.Mvc;
using RotorMonitor.Api.Contracts;

using RotorMonitor.Api.Validation;
using RotorMonitor.Api.Extensions;

namespace RotorMonitor.Api.Endpoints;

public static class ProductionResultEndpoints
{
    public static RouteGroupBuilder MapProductionResultEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/work-orders/production-extension", (ExtensionRequest input,
            RotorMonitor.Api.Data.RotorMonitorDbContext db, CancellationToken ct) =>
                ProductionExtensionService.ApproveAsync(input, null, db, ct))
            .AllowAnonymous().AddEndpointFilter<OptionalBearerEndpointFilter>().RequireRateLimiting("ingestion");
        group.MapPost("/admin/work-orders/production-extension", async (ExtensionRequest input, HttpContext http,
            IConfiguration configuration, RotorMonitor.Api.Data.RotorMonitorDbContext db, CancellationToken ct) =>
        {
            if (http.User.Identity?.IsAuthenticated == true)
            {
                if (!AdminAccess.IsAdmin(http.User)) return Results.Forbid();
                return await ProductionExtensionService.ApproveAsync(input, UserIdentity.Actor(http.User) ?? "", db, ct);
            }

            // Shared settings expose employee IDs. Enable ID-only approvals only on trusted installations.
            if (!configuration.GetValue<bool>("ProductionExtensions:AllowLoginIdOnly"))
                return Results.Unauthorized();
            return await ProductionExtensionService.ApproveByLoginIdAsync(input, db, ct);
        }).AllowAnonymous().AddEndpointFilter<OptionalBearerEndpointFilter>().RequireRateLimiting("ingestion")
            .WithSummary("Approve a further extension using loginID and macAddress or an admin bearer token");
        group.MapGet("/admin/work-orders/production-extension", ProductionExtensionService.HistoryAsync)
            .RequireAuthorization(policy => policy.RequireAssertion(context => AdminAccess.IsAdmin(context.User)));

        group.MapPost("/production-results", AcceptResultAsync)
            .AllowAnonymous()
            .AddEndpointFilter<OptionalBearerEndpointFilter>()
            .RequireRateLimiting("ingestion")
            .WithTags("Production Results").WithSummary("Receive one production result from a machine");
        group.MapPost("/production-results/batch", AcceptBatchAsync)
            .AllowAnonymous()
            .AddEndpointFilter<OptionalBearerEndpointFilter>()
            .RequireRateLimiting("ingestion")
            .WithRequestTimeout("batch")
            .WithTags("Production Results").WithSummary("Receive up to 500 queued production results");
        group.MapGet("/production-results", GetResultsAsync)
            .WithTags("Production Results").WithSummary("Search paged production result history");
        group.MapGet("/production-results/{eventId:guid}", GetResultAsync)
            .WithTags("Production Results").WithSummary("Get full details of one production result");
        return group;
    }

    private static async Task<IResult> GetResultsAsync(
        [AsParameters] ResultQueryParameters parameters,
        HttpRequest request,
        ResultQueryService service,
        CancellationToken cancellationToken)
    {
        var error = ResultQueryService.Validate(parameters, request.Query);
        return error is null
            ? Results.Ok(await service.GetAllAsync(parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }

    private static async Task<IResult> AcceptResultAsync([FromBody] ProductionResultRequest request,
        ProductionResultService service, TimeProvider clock, CancellationToken cancellationToken)
    {
        var error = ProductionResultRequestValidator.Validate(request);
        if (error is not null) return Results.BadRequest(new { error });
        var receivedAt = clock.GetUtcNow();
        try { return Results.Accepted(value: await service.AcceptAsync(request, receivedAt, cancellationToken)); }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new
            {
                request.EventId, accepted = false, retryable = false, code = "INVALID_PRODUCTION_RESULT",
                error = ex.Message, request.ResultAt, serverReceivedAt = receivedAt
            });
        }
        catch (PartTargetFullException ex)
        {
            return Results.Conflict(new { request.EventId, accepted = false, code = "PART_TARGET_FULL",
                error = ex.Message, ex.WorkOrder, ex.PartNo, ex.PassQty, ex.TargetQty });
        }
        catch (WorkOrderProcessFullException ex)
        {
            return Results.Conflict(new { request.EventId, accepted = false, code = "WORK_ORDER_FULL",
                error = ex.Message, ex.WorkOrder, ex.ProcessType });
        }
    }

    private static async Task<IResult> AcceptBatchAsync([FromBody] BatchProductionResultRequest request,
        IServiceScopeFactory scopeFactory,
        Microsoft.Extensions.Options.IOptions<RotorMonitor.Api.Options.PerformanceOptions> options,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (request.Items is null || request.Items.Count is < 1 or > 500)
            return Results.BadRequest(new { error = "Batch must contain between 1 and 500 items." });
        var logger = loggerFactory.CreateLogger("ProductionResultBatch");
        var responses = new BatchProductionResultItemResponse?[request.Items.Count];
        var validIndices = new List<int>(request.Items.Count);
        for (var index = 0; index < request.Items.Count; index++)
        {
            var item = request.Items[index];
            var error = ProductionResultRequestValidator.Validate(item);
            if (error is null)
            {
                validIndices.Add(index);
                continue;
            }

            responses[index] = Failed(index, item?.EventId ?? Guid.Empty,
                StatusCodes.Status400BadRequest, false, error);
        }

        // Parallelize independent machines only. A machine's queued results must
        // commit in input order; timestamp precision is not an ordering primitive.
        await MachineBatchScheduler.RunAsync(validIndices,
            index => MachineRegistrationService.NormalizeMacAddress(request.Items[index].Machine.MacAddress)
                ?? throw new ArgumentException("machine.macAddress must be valid."),
            options.Value.BatchParallelism, async (position, token) =>
            {
                var index = validIndices[position];
                var item = request.Items[index];
                await using var scope = scopeFactory.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<ProductionResultService>();
                try
                {
                    var accepted = await service.AcceptAsync(item, token);
                    responses[index] = new BatchProductionResultItemResponse(
                        index, accepted.EventId, accepted.Accepted, accepted.Duplicate,
                        accepted.AttemptNo, accepted.ReceivedAt, StatusCodes.Status202Accepted,
                        false, null, accepted.Code, accepted.WorkOrder, accepted.PartNo, accepted.PassQty, accepted.TargetQty, accepted.Warnings);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    responses[index] = FromException(index, item.EventId, exception);
                    if (responses[index]!.Status >= 500)
                        logger.LogWarning(exception,
                            "Batch production item {ItemIndex}/{EventId} failed with status {Status}.",
                            index, item.EventId, responses[index]!.Status);
                }
            }, cancellationToken);
        var completed = responses.Select(x => x!).ToArray();
        return Results.Accepted(value: new
        {
            count = completed.Length,
            acceptedCount = completed.Count(x => x.Accepted),
            failedCount = completed.Count(x => !x.Accepted),
            items = completed
        });
    }

    private static BatchProductionResultItemResponse FromException(
        int index, Guid eventId, Exception exception) => exception switch
    {
        PartTargetFullException full => new(index, eventId, false, false, null, null, 409, false, full.Message,
            "PART_TARGET_FULL", full.WorkOrder, full.PartNo, full.PassQty, full.TargetQty),
        WorkOrderProcessFullException full => new(index, eventId, false, false, null, null, 409, false, full.Message,
            "WORK_ORDER_FULL", full.WorkOrder),
        ProductionBusyException => Failed(index, eventId, StatusCodes.Status503ServiceUnavailable,
            true, exception.Message),
        ExternalWorkOrderException => Failed(index, eventId, StatusCodes.Status502BadGateway,
            true, exception.Message),
        ArgumentException => Failed(index, eventId, StatusCodes.Status400BadRequest,
            false, exception.Message),
        InvalidOperationException => Failed(index, eventId, StatusCodes.Status409Conflict,
            false, exception.Message),
        _ => Failed(index, eventId, StatusCodes.Status500InternalServerError,
            true, "Unexpected server error")
    };

    private static BatchProductionResultItemResponse Failed(
        int index, Guid eventId, int status, bool retryable, string error) =>
        new(index, eventId, false, false, null, null, status, retryable, error);

    private static async Task<IResult> GetResultAsync(Guid eventId, ResultQueryService service,
        CancellationToken cancellationToken)
    {
        var result = await service.GetByEventIdAsync(eventId, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }
}
