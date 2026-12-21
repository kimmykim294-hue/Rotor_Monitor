using RotorMonitor.Api.Infrastructure.Services;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Options;
using System.Threading.Channels;

namespace RotorMonitor.Api.MES.Services;

public sealed class MesProductionSyncTrigger
{
    private readonly Channel<bool> _signals = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
        SingleWriter = false
    });
    public void Request() => _signals.Writer.TryWrite(true);
    public ValueTask<bool> WaitAsync(CancellationToken token) => _signals.Reader.WaitToReadAsync(token);
    public void Drain() { while (_signals.Reader.TryRead(out _)) { } }
}

public sealed class MesProductionSyncWorker(
    IServiceScopeFactory scopes,
    IOptions<MesArchiveOptions> options,
    MesProductionSyncTrigger trigger,
    ILogger<MesProductionSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await scopes.WaitForSchemaAsync(stoppingToken);
        if (!options.Value.ProductionSyncEnabled)
        {
            logger.LogInformation("MES production sync is disabled for this environment.");
            return;
        }
        try
        {
            await SyncAsync(stoppingToken);
            var interval = TimeSpan.FromMinutes(Math.Max(1, options.Value.ProductionSyncMinutes));
            while (!stoppingToken.IsCancellationRequested)
            {
                using var cycle = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var timerTask = Task.Delay(interval, cycle.Token);
                var signalTask = trigger.WaitAsync(cycle.Token).AsTask();
                var completed = await Task.WhenAny(timerTask, signalTask);
                cycle.Cancel();
                if (completed == signalTask) trigger.Drain();
                await SyncAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task SyncAsync(CancellationToken token)
    {
        try
        {
            for (var batch = 0; batch < 10; batch++)
            {
                token.ThrowIfCancellationRequested();
                await using var scope = scopes.CreateWorkerAsyncScope();
                var count = await scope.ServiceProvider.GetRequiredService<MesProductionSyncService>()
                    .SyncActiveAsync(Math.Clamp(options.Value.ProductionSyncBatchSize, 1, 100), token);
                if (count == 0) break;
                await Task.Delay(1000, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (MesArchiveException exception)
        { logger.LogWarning("MES production synchronization skipped: {Message}", exception.Message); }
        catch (Exception exception)
        { logger.LogError(exception, "MES production synchronization failed."); }
    }
}
