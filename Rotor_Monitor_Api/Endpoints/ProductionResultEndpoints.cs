using Microsoft.AspNetCore.Mvc;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Services;
using RotorMonitor.Api.Validation;
using RotorMonitor.Api.Extensions;

namespace RotorMonitor.Api.Endpoints;

public static class ProductionResultEndpoints
{
    public static RouteGroupBuilder MapProductionResultEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/production-results", AcceptResultAsync)
            .AllowAnonymous()
            .AddEndpointFilter<OptionalBearerEndpointFilter>()
            .RequireRateLimiting("ingestion")
            .WithTags("Production Results").WithSummary("Receive one production result from a machine");
        group.MapPost("/production-results/batch", AcceptBatchAsync)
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
        ResultQueryService service,
        CancellationToken cancellationToken)
    {
        var error = ResultQueryService.Validate(parameters);
        return error is null
            ? Results.Ok(await service.GetAllAsync(parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }

    private static async Task<IResult> AcceptResultAsync([FromBody] ProductionResultRequest request,
        ProductionResultService service, CancellationToken cancellationToken)
    {
        var error = ProductionResultRequestValidator.Validate(request);
        if (error is not null) return Results.BadRequest(new { error });
        return Results.Accepted(value: await service.AcceptAsync(request, cancellationToken));
    }

    private static async Task<IResult> AcceptBatchAsync([FromBody] BatchProductionResultRequest request,
        IServiceScopeFactory scopeFactory,
        Microsoft.Extensions.Options.IOptions<RotorMonitor.Api.Options.PerformanceOptions> options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (request.Items is null || request.Items.Count is < 1 or > 500)
            return Results.BadRequest(new { error = "Batch must contain between 1 and 500 items." });
        var invalid = request.Items.Select((item, index) => new
        {
            index,
            error = ProductionResultRequestValidator.Validate(item)
        }).FirstOrDefault(x => x.error is not null);
        if (invalid is not null)
            return Results.BadRequest(new { error = invalid.error, itemIndex = invalid.index });

        var responses = new ProductionResultAcceptedResponse[request.Items.Count];
        var batchReceivedAt = timeProvider.GetUtcNow();
        await Parallel.ForEachAsync(Enumerable.Range(0, request.Items.Count),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = options.Value.BatchParallelism,
                CancellationToken = cancellationToken
            }, async (index, token) =>
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<ProductionResultService>();
                // Preserve the order supplied by the machine even though batch items
                // are processed concurrently. One tick is below displayed precision.
                responses[index] = await service.AcceptAsync(
                    request.Items[index], batchReceivedAt.AddTicks(index), token);
            });
        return Results.Accepted(value: new { count = responses.Length, items = responses });
    }

    private static async Task<IResult> GetResultAsync(Guid eventId, ResultQueryService service,
        CancellationToken cancellationToken)
    {
        var result = await service.GetByEventIdAsync(eventId, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }
}
