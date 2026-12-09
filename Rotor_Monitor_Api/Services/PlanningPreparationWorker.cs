using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Services;

public sealed class PlanningPreparationWorker(IServiceScopeFactory scopes, IOptions<PlanningOptions> options,
    SystemJobMonitor monitor, TimeProvider clock) : BackgroundService
{
    private const string Job = "planning-preparation";
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) { await monitor.WaitingAsync(Job, _instance, stoppingToken); return; }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                await monitor.StartedAsync(Job, _instance, stoppingToken);
                var processed = await RunBatchAsync(stoppingToken);
                await monitor.SucceededAsync(Job, _instance, processed, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                await monitor.FailedAsync(Job, _instance, exception, CancellationToken.None);
                try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            }
        } while (await WaitAsync(timer, stoppingToken));
    }

    private async Task<int> RunBatchAsync(CancellationToken token)
    {
        long[] ids;
        StoredMesSession? session;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
            var now = clock.GetUtcNow();
            ids = await db.PlanningSchedules.AsNoTracking()
                .Where(x => (x.PreparationStatus == "WAITING_TARGET" || x.PreparationStatus == "DISCOVERED" || x.PreparationStatus == "RETRY_PENDING" ||
                             x.PreparationStatus == "AUTH_REQUIRED" || x.PreparationStatus == "PARTS_READY" ||
                             x.PreparationStatus == "PREPARING") &&
                            (x.NextRetryAt == null || x.NextRetryAt <= now))
                .OrderBy(x => x.MesTargetDate).ThenBy(x => x.Id)
                .Select(x => x.Id).Take(options.Value.PreparationBatchSize).ToArrayAsync(token);
            session = await scope.ServiceProvider.GetRequiredService<MesSessionStore>().GetLatestActiveAsync(token);
        }
        if (ids.Length == 0 || session?.AccessToken is null) return 0;
        var completed = 0;
        await Parallel.ForEachAsync(ids, new ParallelOptions
        {
            MaxDegreeOfParallelism = options.Value.PreparationParallelism,
            CancellationToken = token
        }, async (id, itemToken) =>
        {
            await using var scope = scopes.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<PlanningPreparationService>()
                .PrepareAsync(id, session, itemToken)) Interlocked.Increment(ref completed);
        });
        return completed;
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken token)
    {
        try { return await timer.WaitForNextTickAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
    }
}
