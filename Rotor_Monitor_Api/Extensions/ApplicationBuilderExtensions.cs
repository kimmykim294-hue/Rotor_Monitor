using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.MES.Services;
using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Planning.Services;
using RotorMonitor.Api.Production.Services;
using Microsoft.AspNetCore.Diagnostics;

using Microsoft.Extensions.Options;
using RotorMonitor.Api.Options;
using System.Diagnostics;

namespace RotorMonitor.Api.Extensions;

public static class ApplicationBuilderExtensions
{
    public static WebApplication UseRotorMonitorApi(this WebApplication app)
    {
        app.UseCors();
        app.Use(async (context, next) =>
        {
            if (!StartupReadiness.IsReady(app.Services) && !context.Request.Path.StartsWithSegments("/health"))
            {
                context.Response.Headers.RetryAfter = "5";
                await Results.Problem(statusCode: 503, title: "Database initialization pending").ExecuteAsync(context);
                return;
            }
            await next();
        });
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
