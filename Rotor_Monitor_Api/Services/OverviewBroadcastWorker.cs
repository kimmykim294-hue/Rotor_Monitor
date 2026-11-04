using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.SignalR;
using RotorMonitor.Api.Realtime;

namespace RotorMonitor.Api.Services;

public sealed class OverviewBroadcastWorker(
    IServiceScopeFactory scopes,
    OverviewSubscriptions subscriptions,
    IHubContext<DashboardHub> hub,
    ILogger<OverviewBroadcastWorker> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                foreach (var days in subscriptions.ActivePeriods())
                {
                    try
                    {
                        // No overlapping rounds; a slow database cannot create a queue of refreshes.
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                        timeout.CancelAfter(TimeSpan.FromSeconds(15));
                        await using var scope = scopes.CreateAsyncScope();
                        var data = await scope.ServiceProvider.GetRequiredService<DashboardQueryService>()
                            .GetOverviewAsync(timeout.Token, days);
                        var comparison = JsonSerializer.SerializeToNode(data, JsonOptions)!;
                        // The moving query end time alone is not a data change.
                        if (comparison["period"] is JsonObject period) period.Remove("to");
                        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(comparison.ToJsonString())));
                        var previous = subscriptions.Latest(days);
                        var snapshot = new OverviewSnapshot(days, version, DateTimeOffset.UtcNow, data);
                        subscriptions.Store(snapshot);
                        var clients = hub.Clients.Group(OverviewSubscriptions.Group(days));
                        if (previous?.Version != version)
                            await clients.SendAsync("OverviewSnapshot", snapshot, timeout.Token);
                        else
                            await clients.SendAsync("OverviewChecked", new { days, version, snapshot.GeneratedAt }, timeout.Token);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception exception)
                    {
                        // Clients detect missing checks and use their bounded HTTP fallback.
                        logger.LogWarning(exception, "Overview broadcast failed for {Days} days", days);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
