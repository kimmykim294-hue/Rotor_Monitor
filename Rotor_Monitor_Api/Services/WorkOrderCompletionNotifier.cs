using Microsoft.AspNetCore.SignalR;
using RotorMonitor.Api.Realtime;

namespace RotorMonitor.Api.Services;

public sealed class WorkOrderCompletionNotifier(
    IHubContext<DashboardHub> hub,
    ILogger<WorkOrderCompletionNotifier> logger)
{
    public async Task NotifyAsync(string workOrder, string processType, int actualQty,
        DateTimeOffset completedAt, CancellationToken token = default)
    {
        try
        {
            await hub.Clients.Group(DashboardHub.ProductionEventsGroup).SendAsync("WorkOrderCompleted", new
            {
                workOrder,
                processType,
                actualQty,
                completedAt,
                completionSource = "LOCAL_PART_TARGETS_REACHED"
            }, token);
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            logger.LogWarning(exception,
                "Work order {WorkOrder} process {ProcessType} completed but realtime notification failed.",
                workOrder, processType);
        }
    }
}
