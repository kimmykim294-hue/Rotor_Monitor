using RotorMonitor.Api.Planning.Services;

namespace RotorMonitor.Api.Extensions;

internal static class PlanningModule
{
    internal static void AddPlanningModule(this IServiceCollection services)
    {
        services.AddScoped<WorkOrderCompletionNotifier>();
        services.AddScoped<WorkOrderService>();
        services.AddScoped<WorkOrderAutoProvisionService>();
        services.AddScoped<PlanningPreparationService>();
        services.AddScoped<PlanningSyncService>();
    }
}
