using RotorMonitor.Api.Monitoring.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Infrastructure.Services;

internal sealed class WorkerDatabaseScope
{
    public bool Background { get; set; }
}

internal static class WorkerScopes
{
    public static IServiceScope CreateWorkerScope(this IServiceScopeFactory factory)
    {
        var scope = factory.CreateScope();
        if (scope.ServiceProvider.GetService<WorkerDatabaseScope>() is { } marker) marker.Background = true;
        return scope;
    }

    public static AsyncServiceScope CreateWorkerAsyncScope(this IServiceScopeFactory factory)
        => new(factory.CreateWorkerScope());

    public static async Task WaitForSchemaAsync(this IServiceScopeFactory factory, CancellationToken token)
    {
        using var scope = factory.CreateScope();
        if (scope.ServiceProvider.GetService<StartupReadiness>() is { } startup)
            await startup.Ready.WaitAsync(token);
    }
}

public sealed class StartupReadiness(IServiceScopeFactory scopes, IOptions<PerformanceOptions> options,
    ILogger<StartupReadiness> logger) : BackgroundService
{
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Ready => ready.Task;
    public static bool IsReady(IServiceProvider provider) => provider.GetRequiredService<StartupReadiness>().Ready.IsCompletedSuccessfully;

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var seconds = 1;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateWorkerAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
                if (!await db.Database.CanConnectAsync(token) || (await db.Database.GetPendingMigrationsAsync(token)).Any())
                    logger.LogWarning("Waiting for PostgreSQL or pending migrations");
                else
                {
                    ready.TrySetResult();
                    break;
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Database startup check failed");
            }
            await Task.Delay(TimeSpan.FromSeconds(seconds), token);
            seconds = Math.Min(30, seconds * 2);
        }
        if (!options.Value.WarmOverviewOnStartup || token.IsCancellationRequested) return;
        try
        {
            await using var scope = scopes.CreateWorkerAsyncScope();
            await scope.ServiceProvider.GetRequiredService<DashboardQueryService>().GetOverviewAsync(token, 1);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Optional overview warm-up failed");
        }
    }
}
