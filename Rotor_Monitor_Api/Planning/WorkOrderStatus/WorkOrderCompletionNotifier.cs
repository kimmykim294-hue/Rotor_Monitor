using RotorMonitor.Api.Infrastructure.Services;
using Microsoft.AspNetCore.SignalR;
using RotorMonitor.Api.Realtime;

namespace RotorMonitor.Api.Planning.Services;

public sealed class WorkOrderCompletionNotifier(
    IHubContext<DashboardHub> hub,
    ILogger<WorkOrderCompletionNotifier> logger,
    ProductionBroadcastWorker? broadcasts = null)
{
    public async Task NotifyAsync(string workOrder, string processType, int actualQty,
        DateTimeOffset completedAt, CancellationToken token = default, string completionSource = "LOCAL_PART_TARGETS_REACHED")
    {
        try
        {
            var payload = new
            {
                workOrder,
                processType,
                actualQty,
                completedAt,
                completionSource
            };
            if (broadcasts is not null)
                broadcasts.Publish("WorkOrderCompleted", payload);
            else
                await hub.Clients.Group(DashboardHub.ProductionEventsGroup).SendAsync("WorkOrderCompleted", payload, token);
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            logger.LogWarning(exception,
                "Work order {WorkOrder} process {ProcessType} completed but realtime notification failed.",
                workOrder, processType);
        }
    }
}
