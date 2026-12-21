using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.Monitoring.Services;
namespace RotorMonitor.Api.Endpoints;

using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Realtime;


public static class ApiEndpointExtensions
{
    public static IEndpointRouteBuilder MapRotorMonitorEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/health", CheckReadinessAsync).AllowAnonymous()
            .WithTags("System")
            .WithSummary("Backward-compatible database readiness check");
        endpoints.MapGet("/health/live", () => Results.Ok(new
            { status = "healthy", at = DateTimeOffset.UtcNow })).AllowAnonymous()
            .WithTags("System").WithSummary("Process liveness check");
        endpoints.MapGet("/health/ready", CheckReadinessAsync).AllowAnonymous()
            .WithTags("System").WithSummary("Database and schema readiness check");
        endpoints.MapGet("/system/database", async (DatabaseDiagnosticsService diagnostics, CancellationToken token) =>
                Results.Ok(await diagnostics.GetAsync(token)))
            .WithTags("System").WithSummary("Database size, table/index usage and queue backlog");
        endpoints.MapGet("/system/database/storage", async (DatabaseDiagnosticsService diagnostics,
                int? page, int? pageSize, string? sort, CancellationToken token) =>
            {
                try { return Results.Ok(await diagnostics.GetStorageAsync(page ?? 1, pageSize ?? 10, sort, token)); }
                catch (ArgumentOutOfRangeException exception) { return Results.BadRequest(new { error = exception.Message }); }
            }).WithTags("System").WithSummary("Paginated database growth and table storage statistics");
        endpoints.MapGet("/metrics", (PerformanceMetrics metrics) => Results.Ok(metrics.Snapshot()))
            .WithTags("System")
            .WithSummary("Process-local performance counters");
        endpoints.MapSystemJobEndpoints();
        endpoints.MapMesRoutes();
        var api = endpoints.MapGroup(string.Empty);
        endpoints.MapAuthEndpoints();
        endpoints.MapMachineAppSettingsEndpoints();
        api.MapWorkOrderEndpoints();
        api.MapProductionResultEndpoints();
        api.MapMachineEndpoints();
        api.MapDashboardEndpoints();
        api.MapProductionIssueEndpoints();
        api.MapMesArchiveEndpoints();
        api.MapModelProfileEndpoints();
        api.MapPlanningEndpoints();
        api.MapOperatorPerformanceEndpoints();
        endpoints.MapHub<DashboardHub>("/hubs/dashboard", options => options.CloseOnAuthenticationExpiration = true);
        return endpoints;
    }

    private static async Task<IResult> CheckReadinessAsync(
        HttpContext context, RotorMonitorDbContext db,
        CancellationToken cancellationToken)
    {
        var checks = new Dictionary<string, string> { ["startup"] = StartupReadiness.IsReady(context.RequestServices) ? "healthy" : "pending" };
        try
        {
            checks["postgresql"] = await db.Database.CanConnectAsync(cancellationToken)
                ? "healthy"
                : "unhealthy";
        }
        catch
        {
            checks["postgresql"] = "unhealthy";
        }

        try
        {
            checks["schema"] = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).Any()
                ? "migration-required"
                : "healthy";
        }
        catch { checks["schema"] = "unhealthy"; }

        var healthy = checks.Values.All(x => x == "healthy");
        return Results.Json(new
        {
            status = healthy ? "healthy" : "unhealthy",
            at = DateTimeOffset.UtcNow,
            checks
        }, statusCode: healthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
    }

}
