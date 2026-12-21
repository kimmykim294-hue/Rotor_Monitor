using RotorMonitor.Api.Infrastructure.Services;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed class DatabaseMonitoringWorker(
    IServiceScopeFactory scopes,
    IOptions<DatabaseMonitoringOptions> options,
    SystemJobMonitor monitor,
    ILogger<DatabaseMonitoringWorker> logger) : BackgroundService
{
    private const string Job = "database-monitoring";
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";
    private readonly HashSet<string> _activeAlertCodes = new(StringComparer.OrdinalIgnoreCase);
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await scopes.WaitForSchemaAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(options.Value.CheckIntervalMinutes));
        try
        {
            do
            {
                try
                {
                    await monitor.StartedAsync(Job, _instance, stoppingToken);
                    await using var pulse = monitor.Pulse(Job, _instance, stoppingToken);
                    await using var scope = scopes.CreateWorkerAsyncScope();
                    var diagnostics = scope.ServiceProvider.GetRequiredService<DatabaseDiagnosticsService>();
                    await diagnostics.CaptureStorageSnapshotAsync(stoppingToken);
                    var alerts = await diagnostics.GetAlertsAsync(stoppingToken);
                    foreach (var alert in alerts)
                    {
                        // Emit only on transition into an alert state. The details
                        // remain visible in System Jobs on every refresh, while the
                        // console no longer repeats the same condition each cycle.
                        if (!_activeAlertCodes.Add(alert.Code)) continue;
                        if (alert.Code.StartsWith("PLANNING_", StringComparison.OrdinalIgnoreCase))
                            logger.LogInformation("Database monitor {Code}: {Message}", alert.Code, alert.Message);
                        else
                            logger.LogWarning("Database monitor {Code}: {Message}", alert.Code, alert.Message);
                    }
                    var currentCodes = alerts.Select(x => x.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    _activeAlertCodes.RemoveWhere(code => !currentCodes.Contains(code));
                    await monitor.SucceededAsync(Job, _instance, alerts.Count, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception exception)
                {
                    logger.LogError(exception, "Database monitoring check failed.");
                    await monitor.FailedAsync(Job, _instance, exception, CancellationToken.None);
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
