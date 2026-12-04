namespace RotorMonitor.Api.Endpoints;

using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Realtime;
using RotorMonitor.Api.Services;

public static class ApiEndpointExtensions
{
    public static IEndpointRouteBuilder MapRotorMonitorEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/health", CheckHealthAsync)
            .WithTags("System")
            .WithSummary("Check API and required dependencies");
        endpoints.MapGet("/metrics", (PerformanceMetrics metrics) => Results.Ok(metrics.Snapshot()))
            .WithTags("System")
            .WithSummary("Process-local performance counters");
        var api = endpoints.MapGroup(string.Empty);
        endpoints.MapAuthEndpoints();
        api.MapWorkOrderEndpoints();
        api.MapProductionResultEndpoints();
        api.MapMachineEndpoints();
        api.MapDashboardEndpoints();
        api.MapProductionIssueEndpoints();
        api.MapMesArchiveEndpoints();
        api.MapModelProfileEndpoints();
        endpoints.MapHub<DashboardHub>("/hubs/dashboard", options => options.CloseOnAuthenticationExpiration = true);
        return endpoints;
    }

    private static async Task<IResult> CheckHealthAsync(
        RotorMonitorDbContext db,
        IHttpClientFactory httpClientFactory,
        CancellationToken cancellationToken)
    {
        var checks = new Dictionary<string, string>();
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

        checks["mesAuthentication"] = await CheckHttpDependencyAsync(
            httpClientFactory.CreateClient("MesAuthentication"), cancellationToken);
        checks["mesData"] = await CheckHttpDependencyAsync(
            httpClientFactory.CreateClient("MesData"), cancellationToken);

        var healthy = checks.Values.All(x => x == "healthy");
        return Results.Json(new
        {
            status = healthy ? "healthy" : "unhealthy",
            at = DateTimeOffset.UtcNow,
            checks
        }, statusCode: healthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<string> CheckHttpDependencyAsync(
        HttpClient client,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, "");
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return (int)response.StatusCode < 500 ? "healthy" : "unhealthy";
        }
        catch
        {
            return "unhealthy";
        }
    }
}
