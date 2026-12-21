using RotorMonitor.Api.MES.Services;

namespace RotorMonitor.Api.Extensions;

internal static class MESModule
{
    internal static void AddMESModule(this IServiceCollection services)
    {
        services.AddScoped<MesArchiveService>();
        services.AddScoped<ModelProfileService>();
        services.AddScoped<MesSessionStore>();
        services.AddSingleton<MesTraffic>();
        services.AddTransient<MesTrafficHandler>();
        services.AddSingleton<MesGroupCache>();
    }
}
