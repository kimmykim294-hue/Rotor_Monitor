using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using RotorMonitor.Api.Realtime;

namespace RotorMonitor.Api.Services;

public sealed class ProductionBroadcastWorker(
    IHubContext<DashboardHub> hub, ILogger<ProductionBroadcastWorker> logger) : BackgroundService
{
    // Only UI notifications enter this queue, after the database commit.
    private readonly Channel<(string Method, object Payload)> messages =
        Channel.CreateBounded<(string Method, object Payload)>(new BoundedChannelOptions(2048)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest
        }, dropped => logger.LogWarning("Dashboard queue full, dropped {Method}", dropped.Method));

    public void Publish(string method, object payload) => messages.Writer.TryWrite((method, payload));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in messages.Reader.ReadAllAsync(stoppingToken))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                await hub.Clients.Group(DashboardHub.ProductionEventsGroup)
                    .SendAsync(message.Method, message.Payload, timeout.Token);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Dashboard broadcast failed for {Method}", message.Method);
            }
        }
    }
}
