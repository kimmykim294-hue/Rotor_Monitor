using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.Monitoring.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Production.Services;

public sealed class ProductionIssueWorker(IServiceScopeFactory scopeFactory, TimeProvider timeProvider,
    SystemJobMonitor monitor,
    ILogger<ProductionIssueWorker> logger) : BackgroundService
{
    private const string Job = "production-issue-verification";
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await scopeFactory.WaitForSchemaAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await monitor.StartedAsync(Job, _instance, stoppingToken);
                await using var pulse = monitor.Pulse(Job, _instance, stoppingToken);
                await using var scope = scopeFactory.CreateWorkerAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
                var now = timeProvider.GetUtcNow();
                var ready = await db.ProductionIssues.AsNoTracking()
                    .Where(x => x.Status == "VERIFYING" && x.ActiveKey != null &&
                        x.VerificationStartedAt <= now.AddMinutes(-5) &&
                        x.LastResultAt <= x.CorrectionResultAt)
                    .OrderBy(x => x.VerificationStartedAt)
                    .Take(100)
                    .Select(x => new { x.Id, x.MachineId })
                    .ToListAsync(stoppingToken);
                foreach (var item in ready)
                {
                    await using var transaction = await db.Database.BeginTransactionAsync(stoppingToken);
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock(741902, hashtext({item.MachineId}))", stoppingToken);
                    var issue = await db.ProductionIssues.SingleAsync(x => x.Id == item.Id, stoppingToken);
                    if (issue.Status == "VERIFYING" && issue.ActiveKey is not null &&
                        issue.VerificationStartedAt <= now.AddMinutes(-5) &&
                        issue.LastResultAt <= issue.CorrectionResultAt)
                    {
                        issue.Status = "RESOLVED";
                        issue.ActiveKey = null;
                        issue.ResolvedAt = now;
                        issue.ResolvedBy = "SYSTEM";
                        issue.ResolutionNote = "Same serial was recorded on the same machine under a new work order; no repeat rejection for five minutes.";
                        db.ProductionIssueActions.Add(new ProductionIssueAction
                        {
                            ProductionIssueId = issue.Id,
                            At = now,
                            Action = "AUTO_RESOLVED",
                            Actor = "SYSTEM",
                            EventId = issue.CorrectionEventId,
                            EventRefId = issue.CorrectionEventRefId,
                            WorkOrder = issue.CorrectionWorkOrder,
                            WorkOrderRefId = issue.CorrectionWorkOrderRefId,
                            Note = issue.ResolutionNote
                        });
                        await db.SaveChangesAsync(stoppingToken);
                    }
                    await transaction.CommitAsync(stoppingToken);
                }
                await monitor.SucceededAsync(Job, _instance, ready.Count, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogError(exception, "Production issue verification failed.");
                await monitor.FailedAsync(Job, _instance, exception, CancellationToken.None);
            }
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
