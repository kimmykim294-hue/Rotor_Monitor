using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Authorization;

namespace RotorMonitor.Api.Realtime;

[Authorize]
public sealed class DashboardHub(OverviewSubscriptions subscriptions) : Hub
{
    public const string ProductionEventsGroup = "production-events";

    public Task SubscribeProductionEvents() =>
        Groups.AddToGroupAsync(Context.ConnectionId, ProductionEventsGroup);

    public Task UnsubscribeProductionEvents() =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, ProductionEventsGroup);

    public async Task SubscribeOverview(int days)
    {
        if (days is not (1 or 7 or 30)) throw new HubException("Unsupported overview period.");
        await UnsubscribeOverview();
        await Groups.AddToGroupAsync(Context.ConnectionId, OverviewSubscriptions.Group(days));
        subscriptions.Add(Context.ConnectionId, days);
        if (subscriptions.Latest(days) is { } snapshot)
            await Clients.Caller.SendAsync("OverviewSnapshot", snapshot);
    }

    public async Task UnsubscribeOverview()
    {
        if (subscriptions.Remove(Context.ConnectionId) is { } days)
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, OverviewSubscriptions.Group(days));
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        subscriptions.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
