using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Authorization;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Realtime;

[Authorize]
public sealed class DashboardHub(OverviewSubscriptions subscriptions) : Hub
{
    public const string ProductionEventsGroup = "production-events";

    public Task SubscribeProductionEvents() =>
        Groups.AddToGroupAsync(Context.ConnectionId, ProductionEventsGroup);

    public Task UnsubscribeProductionEvents() =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, ProductionEventsGroup);

    public async Task SubscribeOverview(int days, string processType = ProductionProcesses.ActiveBalance)
    {
        if (days is not (1 or 7 or 30)) throw new HubException("Unsupported overview period.");
        if (!ProductionProcesses.All.Contains(processType)) throw new HubException("Unsupported process.");
        await UnsubscribeOverview();
        await Groups.AddToGroupAsync(Context.ConnectionId, OverviewSubscriptions.Group(days,processType));
        subscriptions.Add(Context.ConnectionId, days,processType);
        if (subscriptions.Latest(days,processType) is { } snapshot)
            await Clients.Caller.SendAsync("OverviewSnapshot", snapshot);
    }

    public async Task UnsubscribeOverview()
    {
        if (subscriptions.Remove(Context.ConnectionId) is { } scope)
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, OverviewSubscriptions.Group(scope.Days,scope.ProcessType));
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        subscriptions.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
