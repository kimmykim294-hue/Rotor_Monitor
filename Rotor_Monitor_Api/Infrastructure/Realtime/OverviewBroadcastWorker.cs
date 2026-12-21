using RotorMonitor.Api.Monitoring.Services;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.SignalR;
using RotorMonitor.Api.Realtime;

namespace RotorMonitor.Api.Infrastructure.Services;

public sealed class OverviewBroadcastWorker(
    IServiceScopeFactory scopes,
    OverviewSubscriptions subscriptions,
    IHubContext<DashboardHub> hub,
    SystemJobMonitor monitor,
    ILogger<OverviewBroadcastWorker> logger) : BackgroundService
{
    private const string Job = "dashboard-broadcast";
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await scopes.WaitForSchemaAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var active = subscriptions.ActiveScopes().ToArray();
                var failures = 0;
                await monitor.StartedAsync(Job, _instance, stoppingToken);
                await using var pulse = monitor.Pulse(Job, _instance, stoppingToken);
                await Parallel.ForEachAsync(active,new ParallelOptions {
                    MaxDegreeOfParallelism=2,CancellationToken=stoppingToken
                },async (subscription,token)=>
                {
                    var days=subscription.Days;
                    var processType=subscription.ProcessType;
                    try
                    {
                        // No overlapping rounds; a slow database cannot create a queue of refreshes.
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                        timeout.CancelAfter(TimeSpan.FromSeconds(15));
                        await using var scope = scopes.CreateWorkerAsyncScope();
                        var data = await scope.ServiceProvider.GetRequiredService<DashboardQueryService>()
                            .GetOverviewAsync(timeout.Token, days,processType);
                        var comparison = JsonSerializer.SerializeToNode(data, JsonOptions)!;
                        // The moving query end time alone is not a data change.
                        if (comparison["period"] is JsonObject period) period.Remove("to");
                        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(comparison.ToJsonString())));
                        var previous = subscriptions.Latest(days,processType);
                        var snapshot = new OverviewSnapshot(days, version, DateTimeOffset.UtcNow, data,processType);
                        subscriptions.Store(snapshot);
                        var clients = hub.Clients.Group(OverviewSubscriptions.Group(days,processType));
                        if (previous?.Version != version)
                            await clients.SendAsync("OverviewSnapshot", snapshot, timeout.Token);
                        else
                            await clients.SendAsync("OverviewChecked", new { days, processType, version, snapshot.GeneratedAt }, timeout.Token);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception exception)
                    {
                        Interlocked.Increment(ref failures);
                        // Clients detect missing checks and use their bounded HTTP fallback.
                        logger.LogWarning(exception, "Overview broadcast failed for {ProcessType}, {Days} days",processType, days);
                    }
                });
                if (failures > 0)
                    await monitor.FailedAsync(Job, _instance,
                        new InvalidOperationException($"Overview broadcast failed for {failures} of {active.Length} scopes."), stoppingToken);
                else
                    await monitor.SucceededAsync(Job, _instance, active.Length, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
