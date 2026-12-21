using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.Monitoring.Services;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Planning.Services;

public sealed class PlanningSyncWorker(
    IServiceScopeFactory scopes,
    IOptions<PlanningOptions> options,
    TimeProvider clock,
    SystemJobMonitor monitor,
    ILogger<PlanningSyncWorker> logger) : BackgroundService
{
    private const string Job = "planning-discovery";
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await scopes.WaitForSchemaAsync(stoppingToken);
        if (!options.Value.Enabled)
        {
            logger.LogInformation("Planning synchronization is disabled.");
            return;
        }
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await monitor.StartedAsync(Job, _instance, stoppingToken);
                await using var pulse = monitor.Pulse(Job, _instance, stoppingToken);
                var count = await RunDueAsync(stoppingToken);
                await monitor.SucceededAsync(Job, _instance, count, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Planning discovery cycle failed; the API remains available and the next cycle retries.");
                await monitor.FailedAsync(Job, _instance, exception, CancellationToken.None);
            }
            try { if (!await timer.WaitForNextTickAsync(stoppingToken)) break; }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        } while (!stoppingToken.IsCancellationRequested);
    }

    private async Task<int> RunDueAsync(CancellationToken token)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Bangkok");
        var now = clock.GetUtcNow();
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var jobs = new List<(string Type, string Slot, DateTimeOffset From, DateTimeOffset To)>();
        if (local.Hour == options.Value.FullSyncHour)
        {
            var startOfDay = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, local.Offset);
            jobs.Add(("FULL", local.ToString("yyyyMMdd"), startOfDay, startOfDay.AddDays(8).AddTicks(-1)));
        }
        if (local.Hour is 7 or 17)
            jobs.Add(("INCREMENTAL", local.ToString("yyyyMMddHH"), local, local.AddDays(3)));
        if (local.Hour % 2 == 0)
            jobs.Add(("NEAR", local.ToString("yyyyMMddHH"), local, local.AddHours(6)));
        await using (var scope = scopes.CreateWorkerAsyncScope())
        {
            var interrupted = await scope.ServiceProvider.GetRequiredService<PlanningSyncService>().InterruptedAsync(token);
            foreach (var item in interrupted)
                if (!jobs.Any(j => j.Type == item.Type && j.Slot == item.Slot))
                    jobs.Add((item.Type, item.Slot, item.Start, item.End));
        }
        var completed = 0;
        foreach (var job in jobs)
        {
            await using var scope = scopes.CreateWorkerAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<PlanningSyncService>()
                .RunAsync(job.Type, job.Slot, job.From.ToUniversalTime(), job.To.ToUniversalTime(), token)) completed++;
        }
        return completed;
    }
}
