using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.Monitoring.Services;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.MES.Services;

// Read-only cross-check. Aggregate yield cannot identify a particular missing serial.
public sealed class MesYieldAuditWorker(IServiceScopeFactory scopes, MesTraffic traffic, SystemJobMonitor monitor,
    TimeProvider clock, ILogger<MesYieldAuditWorker> logger) : BackgroundService
{
    private const string Job = "mes-yield-audit";
    private readonly string instance = $"{Environment.MachineName}:{Environment.ProcessId}";
    private string cursor = "";
    private sealed record Sample(string Wo, short Process, string GroupName, long Minimum, string LastWo);

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        await scopes.WaitForSchemaAsync(token);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try
            {
                if (traffic.Paused) continue;
                await monitor.StartedAsync(Job, instance, token);
                await using var pulse = monitor.Pulse(Job, instance, token);
                await using var scope = scopes.CreateWorkerAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
                var until = clock.GetUtcNow().AddMinutes(-10);
                var samples = await db.Database.SqlQuery<Sample>($"""
                    WITH recent AS (
                        SELECT DISTINCT d.wo FROM mes_delivery d
                        JOIN mes_wo_attempt a ON a.result_id=d.result_id
                        JOIN mes_wo_route r ON r.id=a.route_id
                        WHERE d.state=8 AND d.result=1 AND d.updated_at BETWEEN {until.AddHours(-2)} AND {until}
                          AND a.state=mes_attempt_state_code('ACCEPTED') AND r.verified AND NOT r.rejected
                          AND d.wo>{cursor} ORDER BY d.wo LIMIT 8
                    ), sent AS (
                        SELECT d.wo,d.process,r.group_name,a.id,a.before_quantity, (SELECT max(wo) FROM recent) AS last_wo
                        FROM recent JOIN mes_delivery d USING(wo)
                        JOIN mes_wo_attempt a ON a.result_id=d.result_id
                        JOIN mes_wo_route r ON r.id=a.route_id
                        WHERE d.state=8 AND d.result=1 AND d.updated_at<={until}
                          AND a.state=mes_attempt_state_code('ACCEPTED') AND r.verified AND NOT r.rejected
                    ), counts AS (
                        SELECT *,count(*) OVER (PARTITION BY wo,process,group_name ORDER BY id DESC) AS pieces
                        FROM sent
                    )
                    SELECT DISTINCT ON (wo,process,group_name) wo AS "Wo",process AS "Process",last_wo AS "LastWo",
                        group_name AS "GroupName",CASE WHEN before_quantity IS NULL THEN max(pieces) OVER (PARTITION BY wo,process,group_name) ELSE greatest(before_quantity,0)+pieces END AS "Minimum"
                    FROM counts
                    ORDER BY wo,process,group_name,(before_quantity IS NULL),id DESC
                    """).ToArrayAsync(token);
                cursor = samples.Length == 0 ? "" : samples[^1].LastWo;
                var warnings = new List<string>();

                foreach (var batch in samples.GroupBy(x => (x.Wo,x.Process)))
                {
                    if (traffic.Paused) break;
                    var profiles = scope.ServiceProvider.GetRequiredService<ModelProfileService>();
                    var data = JsonSerializer.SerializeToElement(await profiles.DiscoverAsync(batch.Key.Wo,
                        batch.Key.Process == 1 ? "ACTIVE_BALANCE" : "AUTO_INSERT_MAGNET_RUBBER", token, allowEmpty: true));
                    foreach (var sample in batch)
                    {
                        int? actual = null;
                        if (data.TryGetProperty("totals", out var totals))
                            foreach (var group in totals.EnumerateObject())
                                if (group.Name.Equals(sample.GroupName, StringComparison.OrdinalIgnoreCase))
                                    actual = group.Value.GetProperty("pass").Deserialize<int?>();
                        if (actual == null || actual < sample.Minimum)
                            warnings.Add($"{sample.Wo}/{sample.GroupName}: expected at least {sample.Minimum}, observed {actual?.ToString() ?? "unknown"}");
                    }
                }
                if (warnings.Count > 0)
                    throw new InvalidOperationException("Review MES yield. No automatic resend. " + string.Join(", ", warnings.Take(6)));
                await monitor.SucceededAsync(Job, instance, samples.Length, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "MES yield audit incomplete");
                await monitor.FailedAsync(Job, instance, ex, token);
            }
        } while (await timer.WaitForNextTickAsync(token));
    }
}
