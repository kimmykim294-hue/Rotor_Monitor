using RotorMonitor.Api.Monitoring.Services;
namespace RotorMonitor.Api.Infrastructure.Services;

public sealed class RetentionWorker(
    IServiceScopeFactory scopeFactory,
    SystemJobMonitor monitor,
    ILogger<RetentionWorker> logger) : BackgroundService
{
    private const string Job = "retention";
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await scopeFactory.WaitForSchemaAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await monitor.StartedAsync(Job, _instance, stoppingToken);
                await using var pulse = monitor.Pulse(Job, _instance, stoppingToken);
                await using var scope = scopeFactory.CreateWorkerAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<RetentionMaintenanceService>();
                var report = await service.RunOnceAsync(stoppingToken);
                logger.LogInformation("Retention pass: {Report}", System.Text.Json.JsonSerializer.Serialize(report));
                var processed = report.DetailBatches + report.HistoryBatches + report.OperationalEvents +
                    report.StatusEvents + report.StatusSpans + report.ProcessChanges + report.Sessions;
                await monitor.SucceededAsync(Job, _instance, processed, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Retention failed; committed batches are safe and the next pass resumes.");
                await monitor.FailedAsync(Job, _instance, exception, CancellationToken.None);
            }
            try { if (!await timer.WaitForNextTickAsync(stoppingToken)) break; }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
