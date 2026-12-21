using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.Monitoring.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Production.Services;

public sealed class WorkOrderGroupBackfillWorker(IServiceScopeFactory scopes,
    SystemJobMonitor monitor,
    ILogger<WorkOrderGroupBackfillWorker> logger) : BackgroundService
{
    private const string Job = "wo-group-backfill";
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await scopes.WaitForSchemaAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await monitor.StartedAsync(Job, _instance, stoppingToken);
                await using var pulse = monitor.Pulse(Job, _instance, stoppingToken);
                await using var scope = scopes.CreateWorkerAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync(stoppingToken);
                // Only one backfill runner per DB. Keep work bounded and release locks between batches.
                await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '500ms'; SET LOCAL statement_timeout = '5s';", stoppingToken);
                var state = await db.Database.SqlQueryRaw<BackfillState>(
                    "SELECT \"LastId\", \"TargetId\" FROM work_order_group_backfill WHERE \"Id\" = 1 FOR UPDATE SKIP LOCKED")
                    .ToListAsync(stoppingToken);
                if (state.Count == 0) { await transaction.RollbackAsync(stoppingToken); }
                else if (state[0].LastId >= state[0].TargetId)
                {
                    logger.LogInformation("WO group history backfill is complete.");
                    await transaction.CommitAsync(stoppingToken);
                    await monitor.SucceededAsync(Job, _instance, 0, stoppingToken);
                    return;
                }
                else
                {
                    var ids = await db.ProductionResultEvents.AsNoTracking()
                        .Where(x => x.Id > state[0].LastId && x.Id <= state[0].TargetId)
                        .OrderBy(x => x.Id).Select(x => x.Id).Take(100).ToArrayAsync(stoppingToken);
                    if (ids.Length > 0)
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            SELECT project_work_order_group(e) FROM production_result_events e
                            WHERE e."Id" = ANY({ids}) ORDER BY e."WorkOrderRefId", e."Id"
                            """, stoppingToken);
                    var next = ids.Length == 0 ? state[0].TargetId : ids[^1];
                    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE work_order_group_backfill SET \"LastId\" = {next} WHERE \"Id\" = 1", stoppingToken);
                    await transaction.CommitAsync(stoppingToken);
                }
                await monitor.SucceededAsync(Job, _instance, 1, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "WO group backfill will retry; production history is unchanged.");
                await monitor.FailedAsync(Job, _instance, exception, CancellationToken.None);
            }
            try { await Task.Delay(1000, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }
    private sealed class BackfillState
    {
        public long LastId { get; set; }
        public long TargetId { get; set; }
    }
}
