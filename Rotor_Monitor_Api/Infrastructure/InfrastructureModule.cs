using RotorMonitor.Api.Infrastructure.Services;

namespace RotorMonitor.Api.Extensions;

internal static class InfrastructureModule
{
    internal static void AddInfrastructureModule(this IServiceCollection services)
    {
        services.AddScoped<RetentionMaintenanceService>();
        services.AddScoped<DatabaseDiagnosticsService>();
    }
}
