using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Realtime;

namespace RotorMonitor.Api.Infrastructure.Services;

public sealed class MesFailureBroadcastWorker(IServiceScopeFactory scopes, IHubContext<DashboardHub> hub,
    ILogger<MesFailureBroadcastWorker> logger) : BackgroundService
{
    public sealed record Snapshot(string[] Ids, DateTimeOffset? Oldest, DateTimeOffset CheckedAt);

    public static async Task<Snapshot> ReadAsync(RotorMonitorDbContext db, CancellationToken token)
    {
        return await db.Database.SqlQueryRaw<Snapshot>("""
            SELECT COALESCE(array_agg(d.result_id::text ORDER BY d.result_id), ARRAY[]::text[]) AS "Ids",
                   min(d.updated_at) AS "Oldest", now() AS "CheckedAt"
            FROM mes_delivery d WHERE state IN (5,6,10,11)
              AND NOT EXISTS (SELECT FROM mes_failure_visibility h
                  WHERE h.result_id=d.result_id AND h.restored_at IS NULL)
            """).SingleAsync(token);
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        await scopes.WaitForSchemaAsync(token);
        Snapshot? previous = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(token))
        {
            try
            {
                using var scope = scopes.CreateWorkerScope();
                var current = await ReadAsync(scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>(), token);
                if (previous != null && current.Oldest == previous.Oldest && current.Ids.SequenceEqual(previous.Ids))
                    continue;
                await hub.Clients.Group(DashboardHub.ProductionEventsGroup)
                    .SendAsync("MesFailuresChanged", current, token);
                previous = current;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not broadcast MES failure status");
            }
        }
    }
}
