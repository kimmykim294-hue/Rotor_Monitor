using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Services;

public sealed class MesDeliveryWorker(IServiceScopeFactory scopes, IOptions<JobControlOptions> options,
    SystemJobMonitor monitor, ILogger<MesDeliveryWorker> logger) : BackgroundService
{
    private const string Job = "mes-delivery";
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        static DateTimeOffset HourStart(DateTimeOffset utc) =>
            new(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);

        // Pick up deliveries already due at the hour when the worker starts or restarts.
        var nextDelivery = HourStart(DateTimeOffset.UtcNow);
        while (!token.IsCancellationRequested)
        {
            try
            {
                await monitor.StartedAsync(Job, _instance, token);
                var boundary = DateTimeOffset.UtcNow.AddSeconds(-30);
                var processed = await DrainAsync(boundary, true, token);
                if (DateTimeOffset.UtcNow >= nextDelivery)
                {
                    boundary = nextDelivery;
                    processed += await DrainAsync(boundary, false, token);
                    nextDelivery = HourStart(DateTimeOffset.UtcNow).AddHours(1);
                }
                await monitor.SucceededAsync(Job, _instance, processed, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception ex) when (!token.IsCancellationRequested)
            { await monitor.FailedAsync(Job, _instance, ex, CancellationToken.None); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
        }
    }

    private async Task<int> DrainAsync(DateTimeOffset boundary, bool prepareOnly, CancellationToken token)
    {
        var processed = 0;
        var remaining = options.Value.MesDeliveryBatchSize;
        while (remaining > 0 && !token.IsCancellationRequested)
        {
            var lanes = Math.Min(options.Value.MesDeliveryParallelism, remaining);
            var results = await Task.WhenAll(Enumerable.Range(0, lanes)
                .Select(_ => DeliverNextAsync(boundary, token, prepareOnly)));
            var changed = results.Count(x => x);
            processed += changed;
            remaining -= lanes;
            if (changed == 0) break;
        }
        return processed;
    }

    private sealed record Candidate(long Id, string Wo, string Process, string State, string? Destination, int Attempts);

    private async Task<bool> DeliverNextAsync(DateTimeOffset boundary, CancellationToken token, bool prepareOnly = false)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
        var profiles = scope.ServiceProvider.GetRequiredService<ModelProfileService>();
        // Recover deliveries parked by older versions after a recommendation lookup miss.
        var missingRecommendation = ModelProfileService.MissingRecommendationPrefix + "%";
        var unusableRecommendation = ModelProfileService.UnusableRecommendationPrefix + "%";
        const string legacyMissingGroup = "No usable group remains on this line. Review the Catalog and MES line info.";
        var candidates = await db.Database.SqlQuery<Candidate>($"""
            SELECT result_id AS "Id",wo AS "Wo",CASE process WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END AS "Process",mes_delivery_state_name(state) AS "State",destination::text AS "Destination",attempts AS "Attempts" FROM mes_delivery
            WHERE received_at < {boundary} AND updated_at < {boundary} AND
                (next_retry_at IS NULL OR next_retry_at <= now()) AND
                EXISTS(SELECT 1 FROM production_result_events e WHERE e."Id"=mes_delivery.result_id) AND
                ((state=mes_delivery_state_code('QUEUED') AND NOT {prepareOnly}) OR
                  (state=mes_delivery_state_code('NEEDS_REVIEW') AND (detail LIKE {missingRecommendation} OR detail LIKE {unusableRecommendation} OR detail={legacyMissingGroup})) OR
                  state IN (mes_delivery_state_code('WAITING_PROFILE'),mes_delivery_state_code('VERIFYING_GROUP'),mes_delivery_state_code('SENT_PENDING_PROFILE'),mes_delivery_state_code('SENDING'),mes_delivery_state_code('GROUP_NOT_FOUND'),mes_delivery_state_code('SEND_FAILED')))
            ORDER BY received_at,result_id LIMIT 64
            """).ToArrayAsync(token);
        // Session locks survive our short transactions, but are released on process
        // failure. One WO/process serializes both F/R quota and first-group discovery.
        await db.Database.OpenConnectionAsync(token);
        try
        {
            foreach (var candidate in candidates)
            {
                var key = $"mes-delivery:{candidate.Wo}:{candidate.Process}";
                var locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock(hashtextextended({key},0)) AS \"Value\"").SingleAsync(token);
                if (!locked) continue;
                try
                {
                    var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE mes_delivery SET state=mes_delivery_state_code('SENDING'),detail=NULL,attempts=attempts+1,updated_at=now()
                        WHERE result_id={candidate.Id} AND updated_at < {boundary} AND
                            (next_retry_at IS NULL OR next_retry_at <= now()) AND
                            EXISTS(SELECT 1 FROM production_result_events e WHERE e."Id"=mes_delivery.result_id) AND
                            ((state=mes_delivery_state_code('QUEUED') AND NOT {prepareOnly}) OR
                              (state=mes_delivery_state_code('NEEDS_REVIEW') AND (detail LIKE {missingRecommendation} OR detail LIKE {unusableRecommendation} OR detail={legacyMissingGroup})) OR
                              state IN (mes_delivery_state_code('WAITING_PROFILE'),mes_delivery_state_code('VERIFYING_GROUP'),mes_delivery_state_code('SENT_PENDING_PROFILE'),mes_delivery_state_code('SENDING'),mes_delivery_state_code('GROUP_NOT_FOUND'),mes_delivery_state_code('SEND_FAILED')))
                        """, token);
                    if (changed == 0) continue;
                    WorkOrderDeliveryPlanService.Outcome outcome;
                    try
                    {
                        if (candidate.State == "SENT_PENDING_PROFILE")
                        {
                            // Legacy successful trials must never be resent when upgrading.
                            var station = System.Text.Json.JsonSerializer.Deserialize<MesTrialStation>(candidate.Destination ?? "null")
                                ?? throw new ModelProfileException("The accepted legacy trial is missing its destination. Review its history without resending.", 409);
                            await profiles.DiscoverDestinationAsync(candidate.Id, token, station.Group);
                            outcome = new("SENT", "Legacy accepted trial confirmed in MES history.", candidate.Destination);
                        }
                        else outcome = await new WorkOrderDeliveryPlanService(db, profiles).ProcessAsync(candidate.Id, prepareOnly, token);
                    }
                    catch (ModelProfileException ex)
                    {
                        // Preserve accepted/verification intent even when profile persistence
                        // or a session lookup fails; the next pass never resends accepted work.
                        var pending = await db.Database.SqlQuery<bool>($"""
                            SELECT EXISTS(SELECT 1 FROM mes_wo_attempt WHERE result_id={candidate.Id}
                                AND state IN (mes_attempt_state_code('VERIFYING'),mes_attempt_state_code('ACCEPTED'))) AS "Value"
                            """).SingleAsync(CancellationToken.None);
                        outcome = new(candidate.State == "SENT_PENDING_PROFILE" ? "SENT_PENDING_PROFILE" : pending ? "VERIFYING_GROUP" : ex.StatusCode >= 500 || ex.Message.Contains("login", StringComparison.OrdinalIgnoreCase)
                            ? "WAITING_PROFILE" : "NEEDS_REVIEW", ex.Message);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "MES delivery failed for result {ResultId}", candidate.Id);
                        outcome = new("UNVERIFIED", "Delivery was interrupted. Check the recorded attempt before retrying.");
                    }
                    // Verification/group discovery is a state machine, not a failure retry:
                    // it must advance to the next candidate immediately. Backoff is reserved
                    // for unavailable authentication/MES and interrupted sends.
                    var retry = outcome.State is "SENT" or "QUEUED" or "VERIFYING_GROUP" or "GROUP_NOT_FOUND" or
                        "SENT_PENDING_PROFILE" or "NEEDS_REVIEW" or "WO_FULL" or "EXCLUDED_NG"
                        ? (DateTimeOffset?)null :
                        DateTimeOffset.UtcNow.AddSeconds(Math.Min(options.Value.MesRetryMaximumMinutes * 60,
                            options.Value.MesRetryBaseSeconds * Math.Pow(2, Math.Min(candidate.Attempts, 10)) + Random.Shared.Next(0, 15)));
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE mes_delivery SET state=mes_delivery_state_code({outcome.State}),detail={outcome.Detail},
                            destination=COALESCE({outcome.Destination}::jsonb,destination),updated_at=now(),next_retry_at={retry}
                            WHERE result_id={candidate.Id}
                        """, CancellationToken.None);
                    return true;
                }
                finally
                {
                    await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock(hashtextextended({key},0))", CancellationToken.None);
                }
            }
            return false;
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
