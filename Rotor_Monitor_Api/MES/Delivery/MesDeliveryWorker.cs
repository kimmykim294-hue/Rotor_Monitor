using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.Monitoring.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class MesDeliveryWorker(IServiceScopeFactory scopes, IOptions<JobControlOptions> options,
    SystemJobMonitor monitor, ILogger<MesDeliveryWorker> logger, MesTraffic? traffic = null) : BackgroundService
{
    private const string Job = "mes-delivery";
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        await scopes.WaitForSchemaAsync(token);
        static DateTimeOffset HourStart(DateTimeOffset utc) =>
            new(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);

        var nextTwinCheck = DateTimeOffset.MinValue;
        while (!token.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(5);
            try
            {
                await monitor.StartedAsync(Job, _instance, token);
                await using var pulse = monitor.Pulse(Job, _instance, token);
                var now = DateTimeOffset.UtcNow;
                if (traffic?.Paused == true)
                {
                    await monitor.WaitingAsync(Job, _instance, token);
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                    continue;
                }
                // Keep immediate preparation and hourly deliveries independently bounded.
                var lanes = options.Value.MesDeliveryParallelism;
                int processed;
                if (lanes == 1)
                {
                    processed = await DrainLanesAsync(HourStart(now), false, token, 1);
                    processed += await DrainLanesAsync(now, true, token, 1);
                }
                else
                {
                    var prep = Math.Max(1, lanes / 3);
                    processed = (await Task.WhenAll(DrainLanesAsync(HourStart(now), false, token, lanes - prep),
                        DrainLanesAsync(now, true, token, prep))).Sum();
                }
                using var scope = scopes.CreateWorkerScope();
                var recheck = new MesDeliveryRecheckService(
                    scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>(),
                    scope.ServiceProvider.GetRequiredService<ModelProfileService>());
                if (now >= nextTwinCheck)
                {
                    await recheck.ScheduleTwinChecksAsync(token);
                    nextTwinCheck = now.AddMinutes(5);
                }
                await recheck.RetryDueAsync(token);
                await monitor.SucceededAsync(Job, _instance, processed, token);
                // A lane may spend one slot finding that another lane owns the only WO.
                // Keep draining under load, but never busy-spin on an empty or failed batch.
                var budget = options.Value.MesDeliveryBatchSize;
                if (processed >= Math.Max(1, budget - options.Value.MesDeliveryParallelism + 1))
                    delay = TimeSpan.FromMilliseconds(250);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex) when (!token.IsCancellationRequested)
            { await monitor.FailedAsync(Job, _instance, ex, CancellationToken.None); }
            try { await Task.Delay(delay, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
        }
    }

    private Task<int> DrainAsync(DateTimeOffset boundary, bool prepareOnly, CancellationToken token) =>
        DrainLanesAsync(boundary, prepareOnly, token, options.Value.MesDeliveryParallelism);

    private async Task<int> DrainLanesAsync(DateTimeOffset boundary, bool prepareOnly, CancellationToken token, int parallelism)
    {
        var remaining = options.Value.MesDeliveryBatchSize;
        var lanes = Math.Min(parallelism, remaining);
        async Task<int> RunLaneAsync()
        {
            var completed = 0;
            var batch = new Queue<Candidate>();
            while (!token.IsCancellationRequested && traffic?.Paused != true &&
                Interlocked.Decrement(ref remaining) >= 0)
            {
                var reused = batch.Count > 0;
                if (!await DeliverCandidateAsync(boundary, token, prepareOnly, batch) &&
                    (!reused || !await DeliverCandidateAsync(boundary, token, prepareOnly, batch))) break;
                completed++;
            }
            return completed;
        }
        return (await Task.WhenAll(Enumerable.Range(0, lanes).Select(_ => RunLaneAsync()))).Sum();
    }
}
