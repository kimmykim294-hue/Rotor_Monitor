using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using RotorMonitor.Api.Realtime;

namespace RotorMonitor.Api.Infrastructure.Services;

public sealed class ProductionBroadcastWorker(
    IHubContext<DashboardHub> hub, ILogger<ProductionBroadcastWorker> logger) : BackgroundService
{
    private int resync;
    // Only UI notifications enter this queue, after the database commit.
    private readonly Channel<(string Method, object Payload)> messages =
        Channel.CreateBounded<(string Method, object Payload)>(new BoundedChannelOptions(2048)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });

    public void Publish(string method, object payload)
    {
        if (!messages.Writer.TryWrite((method, payload)) && Interlocked.Exchange(ref resync, 1) == 0)
            logger.LogWarning("Dashboard stream saturated. Requesting a snapshot refresh.");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in messages.Reader.ReadAllAsync(stoppingToken))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                if (Interlocked.Exchange(ref resync, 0) == 1)
                    await hub.Clients.Group(DashboardHub.ProductionEventsGroup).SendAsync("RefreshProduction", timeout.Token);
                await hub.Clients.Group(DashboardHub.ProductionEventsGroup)
                    .SendAsync(message.Method, message.Payload, timeout.Token);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                Interlocked.Exchange(ref resync, 1);
                logger.LogWarning(exception, "Dashboard broadcast failed for {Method}", message.Method);
            }
        }
    }
}
