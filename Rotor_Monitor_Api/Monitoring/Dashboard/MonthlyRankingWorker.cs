using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed class MonthlyRankingWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<MonthlyRankingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await scopes.WaitForSchemaAsync(ct);
        await Task.Yield();
        while (!ct.IsCancellationRequested)
        {
            foreach (var process in ProductionProcesses.All)
            {
                try
                {
                    await using var scope = scopes.CreateWorkerAsyncScope();
                    var service = scope.ServiceProvider.GetRequiredService<MonthlyRankingService>();
                    foreach (var month in service.DueMonths())
                        if (await service.CloseAsync(process, month, null, null, ct))
                            logger.LogInformation("Finalized {Process} ranking for {Month}", process, month);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex) { logger.LogError(ex, "Ranking close failed for {Process}, retry next hour", process); }
            }
            var now = clock.GetUtcNow();
            await Task.Delay(TimeSpan.FromHours(1) - TimeSpan.FromTicks(now.Ticks % TimeSpan.TicksPerHour), clock, ct);
        }
    }
}
