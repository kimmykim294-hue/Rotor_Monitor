using Microsoft.AspNetCore.Diagnostics;
using RotorMonitor.Api.Services;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Options;
using System.Diagnostics;

namespace RotorMonitor.Api.Extensions;

public static class ApplicationBuilderExtensions
{
    public static WebApplication UseRotorMonitorApi(this WebApplication app)
    {
        app.UseCors();
        app.UseResponseCompression();
        app.UseRequestTimeouts();
        app.UseMiddleware<PerformanceMetricsMiddleware>();
        app.UseAuthentication();
        app.UseConfiguredSwagger();
        app.UseRateLimiter();
        app.UseAuthorization();
        app.UseExceptionHandler(errorApp => errorApp.Run(WriteProblemAsync));
        return app;
    }

    public static async Task WarmApplicationAsync(
        this WebApplication app,
        CancellationToken cancellationToken = default)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var performance = scope.ServiceProvider.GetRequiredService<IOptions<PerformanceOptions>>().Value;
        if (performance.WarmOverviewOnStartup)
        {
            var started = Stopwatch.GetTimestamp();
            await scope.ServiceProvider.GetRequiredService<DashboardQueryService>()
                .GetOverviewAsync(cancellationToken, 1);
            app.Logger.LogInformation("Overview startup warm-up completed in {ElapsedMilliseconds} ms.",
                Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static async Task WriteProblemAsync(HttpContext context)
    {
        var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
        var status = exception switch
        {
            BadHttpRequestException badRequest => badRequest.StatusCode,
            ProductionBusyException => StatusCodes.Status503ServiceUnavailable,
            ArgumentException => StatusCodes.Status400BadRequest,
            InvalidOperationException => StatusCodes.Status409Conflict,
            ExternalWorkOrderException => StatusCodes.Status502BadGateway,
            MesArchiveException mes => mes.StatusCode,
            _ => StatusCodes.Status500InternalServerError
        };
        context.Response.StatusCode = status;
        if (exception is ProductionBusyException) context.Response.Headers.RetryAfter = "1";
        await Results.Problem(
            statusCode: status,
            title: status == 500 ? "Unexpected server error" : exception?.Message)
            .ExecuteAsync(context);
    }
}
