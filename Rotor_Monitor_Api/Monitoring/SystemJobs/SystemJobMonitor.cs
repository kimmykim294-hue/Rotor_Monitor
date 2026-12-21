using RotorMonitor.Api.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed class SystemJobMonitor(IServiceScopeFactory scopes, TimeProvider clock, ILogger<SystemJobMonitor> logger)
{
    public async Task StartedAsync(string job, string instance, CancellationToken token)
        => await WriteAsync(job, instance, "RUNNING", true, null, null, token);

    public async Task SucceededAsync(string job, string instance, int processed, CancellationToken token)
        => await WriteAsync(job, instance, "HEALTHY", false, processed, null, token);

    public async Task FailedAsync(string job, string instance, Exception exception, CancellationToken token)
    {
        logger.LogError(exception, "System job {Job} failed on {Instance}", job, instance);
        await WriteAsync(job, instance, "DEGRADED", false, null, exception.Message, token);
    }

    public async Task WaitingAsync(string job, string instance, CancellationToken token)
        => await WriteAsync(job, instance, "HEALTHY", false, 0, null, token);

    public IAsyncDisposable Pulse(string job, string instance, CancellationToken token)
        => new Heartbeat(scopes, logger, job, instance, token);

    private sealed class Heartbeat : IAsyncDisposable
    {
        private readonly CancellationTokenSource stop;
        private readonly Task loop;
        public Heartbeat(IServiceScopeFactory scopes, ILogger logger, string job, string instance, CancellationToken token)
        {
            stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            loop = RunAsync(scopes, logger, job, instance, stop.Token);
        }

        private static async Task RunAsync(IServiceScopeFactory scopes, ILogger logger, string job, string instance, CancellationToken token)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    await using var scope = scopes.CreateWorkerAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE system_job_status SET last_heartbeat_at=now(),updated_at=now()
                        WHERE job_name={job} AND instance_id={instance} AND status='RUNNING'
                        """, token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                { logger.LogWarning(ex, "Heartbeat failed for {Job}", job); }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            try { await loop; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally { stop.Dispose(); }
        }
    }

    private async Task WriteAsync(string job, string instance, string status, bool started,
        int? processed, string? error, CancellationToken token)
    {
        try
        {
            await using var scope = scopes.CreateWorkerAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
            var now = clock.GetUtcNow();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO system_job_status(job_name,instance_id,status,last_started_at,last_completed_at,
                    last_succeeded_at,last_heartbeat_at,last_duration_ms,last_processed_count,
                    consecutive_failures,last_error,updated_at)
                VALUES ({job},{instance},{status},{(started ? now : (DateTimeOffset?)null)},
                    {(started ? (DateTimeOffset?)null : now)},{(status == "HEALTHY" ? now : (DateTimeOffset?)null)},
                    {now},{(long?)null},{processed ?? 0},{(status == "DEGRADED" ? 1 : 0)},{error},{now})
                ON CONFLICT(job_name) DO UPDATE SET instance_id=EXCLUDED.instance_id,status=EXCLUDED.status,
                    last_started_at=CASE WHEN {started} THEN EXCLUDED.last_started_at ELSE system_job_status.last_started_at END,
                    last_completed_at=CASE WHEN {started} THEN system_job_status.last_completed_at ELSE EXCLUDED.last_completed_at END,
                    last_succeeded_at=CASE WHEN EXCLUDED.status='HEALTHY' THEN EXCLUDED.last_succeeded_at ELSE system_job_status.last_succeeded_at END,
                    last_heartbeat_at=EXCLUDED.last_heartbeat_at,
                    last_duration_ms=CASE WHEN {started} OR system_job_status.last_started_at IS NULL THEN system_job_status.last_duration_ms
                        ELSE GREATEST(0,(EXTRACT(EPOCH FROM (EXCLUDED.last_completed_at-system_job_status.last_started_at))*1000)::bigint) END,
                    last_processed_count=CASE WHEN {started} THEN system_job_status.last_processed_count ELSE EXCLUDED.last_processed_count END,
                    consecutive_failures=CASE WHEN EXCLUDED.status='DEGRADED' THEN system_job_status.consecutive_failures+1
                        WHEN EXCLUDED.status='HEALTHY' THEN 0 ELSE system_job_status.consecutive_failures END,
                    last_error=CASE WHEN EXCLUDED.status='DEGRADED' THEN EXCLUDED.last_error
                        WHEN EXCLUDED.status='HEALTHY' THEN NULL ELSE system_job_status.last_error END,
                    updated_at=EXCLUDED.updated_at
                """, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            // Monitoring must never terminate the worker it observes.
            logger.LogWarning(exception, "Could not persist heartbeat for system job {Job}", job);
        }
    }
}
