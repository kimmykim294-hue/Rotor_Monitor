using RotorMonitor.Api.Monitoring.Services;

namespace RotorMonitor.Api.Extensions;

internal static class MonitoringModule
{
    internal static void AddMonitoringModule(this IServiceCollection services)
    {
        services.AddScoped<MachineProductionHistoryService>();
        services.AddScoped<MachineActivityTimelineService>();
        services.AddScoped<ResultQueryService>();
        services.AddScoped<DashboardQueryService>();
        services.AddScoped<OperatorPerformanceService>();
        services.AddScoped<MonthlyRankingService>();
        services.AddSingleton<SystemJobMonitor>();
    }
}
