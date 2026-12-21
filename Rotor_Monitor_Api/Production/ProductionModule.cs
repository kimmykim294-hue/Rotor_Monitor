using RotorMonitor.Api.Production.Services;

namespace RotorMonitor.Api.Extensions;

internal static class ProductionModule
{
    internal static void AddProductionModule(this IServiceCollection services)
    {
        services.AddScoped<ShiftResolver>();
        services.AddScoped<ProductionResultService>();
        services.AddScoped<MachineRegistrationService>();
        services.AddScoped<MachineService>();
        services.AddScoped<ProductionHourlySummaryService>();
        services.AddScoped<OperatorHourlySummaryService>();
        services.AddScoped<ProductionIssueService>();
    }
}
