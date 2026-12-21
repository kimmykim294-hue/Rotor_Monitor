using RotorMonitor.Api.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class MesDeliveryWorker
{
    private sealed record Candidate(long Id, string Wo, string Process, string State, string? Destination, int Attempts, DateTimeOffset UpdatedAt, DateTimeOffset ReceivedAt, bool ManualRoute);

    private Task<bool> DeliverNextAsync(DateTimeOffset boundary, CancellationToken token, bool prepareOnly = false) =>
        DeliverCandidateAsync(boundary, token, prepareOnly, new Queue<Candidate>());

    private async Task<bool> DeliverCandidateAsync(DateTimeOffset boundary, CancellationToken token, bool prepareOnly, Queue<Candidate> batch)
    {
        using var scope = scopes.CreateWorkerScope();
        var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
        var profiles = scope.ServiceProvider.GetRequiredService<ModelProfileService>();
        // Recover deliveries parked by older versions after a recommendation lookup miss.
        var missingRecommendation = ModelProfileService.MissingRecommendationPrefix + "%";
        var unusableRecommendation = ModelProfileService.UnusableRecommendationPrefix + "%";
        const string legacyMissingGroup = "No usable group remains on this line. Review the Catalog and MES line info.";
        // First attempts can discover the WO route immediately. Keep the cooldown for verification and retries.
        var cutoff = prepareOnly ? boundary.AddSeconds(-30) : boundary;
        var verifyCutoff = boundary.AddSeconds(-options.Value.MesVerificationSeconds);
        // Choose one head per WO/process before applying the page limit. A deep queue
        // for one locked order must not hide other orders from the remaining lanes.
        if (batch.Count == 0)
        {
            var candidates = await db.Database.SqlQuery<Candidate>($"""
            SELECT * FROM (SELECT DISTINCT ON (wo,process) result_id AS "Id",wo AS "Wo",CASE process WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END AS "Process",mes_delivery_state_name(state) AS "State",destination::text AS "Destination",attempts AS "Attempts",updated_at AS "UpdatedAt",received_at AS "ReceivedAt",
                coalesce(state=1 AND detail={RouteRecoveryService.QueuedDetail},false) AS "ManualRoute" FROM mes_delivery
            WHERE state IN (1,2,3,4,5,6,7,10) AND received_at < {boundary} AND
                (updated_at < {cutoff}
                 OR ({prepareOnly} AND state=4 AND updated_at < {verifyCutoff})
                 OR ({prepareOnly} AND attempts=0 AND state IN (mes_delivery_state_code('QUEUED'),mes_delivery_state_code('WAITING_PROFILE')))
                 OR (NOT {prepareOnly} AND state=mes_delivery_state_code('QUEUED') AND destination IS NOT NULL)) AND
                NOT EXISTS (SELECT FROM mes_delivery_locks l WHERE l.wo=mes_delivery.wo AND l.process=mes_delivery.process
                    AND ({prepareOnly} OR l.next_retry_at>now())
                    AND NOT (mes_delivery.state=4 AND l.probe_result_id IS NOT DISTINCT FROM mes_delivery.result_id
                        AND EXISTS (SELECT FROM mes_wo_attempt a WHERE a.result_id=mes_delivery.result_id
                            AND a.state IN (mes_attempt_state_code('VERIFYING'),mes_attempt_state_code('ACCEPTED'))))) AND
                (next_retry_at IS NULL OR next_retry_at <= now()) AND
                NOT (state=mes_delivery_state_code('WAITING_PROFILE')
                    AND coalesce(detail,'') LIKE 'Another piece is awaiting MES verification for this WO/part.%'
                    AND EXISTS (SELECT FROM mes_delivery blocked WHERE blocked.wo=mes_delivery.wo
                        AND blocked.process=mes_delivery.process AND blocked.state=mes_delivery_state_code('UNVERIFIED')
                        AND NOT EXISTS (SELECT FROM mes_delivery child WHERE child.wo=blocked.wo
                            AND child.process=blocked.process AND child.result_id::text=blocked.destination->>'ReviewProbeId'
                            AND child.state=mes_delivery_state_code('SENT'))
                        AND EXISTS (SELECT FROM mes_wo_attempt a WHERE a.result_id=blocked.result_id
                            AND a.state IN (mes_attempt_state_code('UNKNOWN'),mes_attempt_state_code('RESERVED'))))) AND
                EXISTS(SELECT 1 FROM production_result_events e WHERE e."Id"=mes_delivery.result_id) AND
                ((state=mes_delivery_state_code('QUEUED') AND (NOT {prepareOnly} OR (attempts=0 AND destination IS NULL))) OR
                  (state=mes_delivery_state_code('NEEDS_REVIEW') AND (detail LIKE {missingRecommendation} OR detail LIKE {unusableRecommendation} OR detail={legacyMissingGroup})) OR
                  state IN (mes_delivery_state_code('WAITING_PROFILE'),mes_delivery_state_code('VERIFYING_GROUP'),mes_delivery_state_code('SENT_PENDING_PROFILE'),mes_delivery_state_code('SENDING'),mes_delivery_state_code('GROUP_NOT_FOUND'),mes_delivery_state_code('SEND_FAILED')))
            ORDER BY wo,process,(state=4) DESC,received_at,result_id) heads
            ORDER BY ("State"='VERIFYING_GROUP') DESC,"ReceivedAt","Id" LIMIT 64
            """).ToArrayAsync(token);
            foreach (var row in candidates) batch.Enqueue(row);
        }
        if (batch.Count == 0) return false;
        while (batch.TryDequeue(out var candidate))
        {
            if (traffic?.Paused == true) break;
            var key = $"mes-delivery:{candidate.Wo}:{candidate.Process}";
            await using var lease = await DeliveryLease.TryAcquireAsync(db, key, token);
            if (lease == null) continue;
            var result = await DispatchAsync(db, profiles, candidate, lease, prepareOnly,
                missingRecommendation, unusableRecommendation, legacyMissingGroup);
            if (result.HasValue) return result.Value;
        }
        return false;
    }

    // Null means another lane changed the candidate. Continue with the cached batch.
    private async Task<bool?> DispatchAsync(RotorMonitorDbContext db, ModelProfileService profiles,
        Candidate candidate, DeliveryLease lease, bool prepareOnly, string missingRecommendation,
        string unusableRecommendation, string legacyMissingGroup)
    {
        var token = lease.Token;
        // Candidates may predate another lane's lock response. Re-check under
        // the session lock and durably consume this hour before any HTTP call.
        var claims = await db.Database.SqlQuery<bool>($"""
            WITH claimed AS (
            UPDATE mes_delivery SET state=mes_delivery_state_code('SENDING'),detail=NULL,attempts=attempts+1,updated_at=now()
            WHERE result_id={candidate.Id} AND state=mes_delivery_state_code({candidate.State}) AND updated_at={candidate.UpdatedAt} AND attempts={candidate.Attempts} AND
                NOT EXISTS (SELECT FROM mes_delivery_locks l WHERE l.wo=mes_delivery.wo AND l.process=mes_delivery.process
                    AND ({prepareOnly} OR l.next_retry_at>now())
                    AND NOT (mes_delivery.state=4 AND l.probe_result_id IS NOT DISTINCT FROM mes_delivery.result_id
                        AND EXISTS (SELECT FROM mes_wo_attempt a WHERE a.result_id=mes_delivery.result_id
                            AND a.state IN (mes_attempt_state_code('VERIFYING'),mes_attempt_state_code('ACCEPTED'))))) AND
                (next_retry_at IS NULL OR next_retry_at <= now()) AND
                EXISTS(SELECT 1 FROM production_result_events e WHERE e."Id"=mes_delivery.result_id) AND
                ((state=mes_delivery_state_code('QUEUED') AND (NOT {prepareOnly} OR (attempts=0 AND destination IS NULL))) OR
                  (state=mes_delivery_state_code('NEEDS_REVIEW') AND (detail LIKE {missingRecommendation} OR detail LIKE {unusableRecommendation} OR detail={legacyMissingGroup})) OR
                  state IN (mes_delivery_state_code('WAITING_PROFILE'),mes_delivery_state_code('VERIFYING_GROUP'),mes_delivery_state_code('SENT_PENDING_PROFILE'),mes_delivery_state_code('SENDING'),mes_delivery_state_code('GROUP_NOT_FOUND'),mes_delivery_state_code('SEND_FAILED')))
            RETURNING wo,process,result_id
            ), reserved AS (
                UPDATE mes_delivery_locks l SET probe_result_id=c.result_id,
                    next_retry_at=mes_next_hour(now()),last_attempt_at=now()
                FROM claimed c WHERE c.wo=l.wo AND c.process=l.process
                    AND {candidate.State}<>'VERIFYING_GROUP'
                RETURNING 1
            )
            SELECT EXISTS(SELECT FROM reserved) AS "Value" FROM claimed
            """).ToArrayAsync(token);
        if (claims.Length == 0) return null;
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
            else
            {
                MesTrialStation[]? selected = null;
                if (candidate.ManualRoute)
                    selected = [System.Text.Json.JsonSerializer.Deserialize<MesTrialStation>(candidate.Destination ?? "null")
                        ?? throw new ModelProfileException("Manual destination is missing. Review the route.", 409)];
                outcome = await new WorkOrderDeliveryPlanService(db, profiles)
                    .ProcessAsync(candidate.Id, prepareOnly, token, selected, unlockProbe: claims.Single());
            }
        }
        catch (ModelProfileException ex)
        {
            // Preserve accepted/verification intent even when profile persistence
            // or a session lookup fails; the next pass never resends accepted work.
            var pending = await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT 1 FROM mes_wo_attempt WHERE result_id={candidate.Id}
                    AND state IN (mes_attempt_state_code('VERIFYING'),mes_attempt_state_code('ACCEPTED'))) AS "Value"
                """).SingleAsync(CancellationToken.None);
            outcome = new(candidate.State == "SENT_PENDING_PROFILE" ? "SENT_PENDING_PROFILE" : pending ? "VERIFYING_GROUP" : ex.StatusCode >= 500 || ex.StatusCode is 401 or 403 || ex.Message.Contains("login", StringComparison.OrdinalIgnoreCase)
                ? "WAITING_PROFILE" : "NEEDS_REVIEW", ex.Message);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A response may already be durable even when shutdown interrupts profile/queue persistence.
            // Keep the original probe eligible for verification, never replay an uncertain POST.
            await InterruptedDeliveryRecovery.RecoverInterruptedAsync(db, candidate.Id, candidate.State);
            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "MES delivery failed for result {ResultId}", candidate.Id);
            var reason = ex switch
            {
                OperationCanceledException => "Request canceled or timed out",
                Npgsql.PostgresException sql => $"Database error {sql.SqlState}",
                HttpRequestException http => $"HTTP request failed ({http.HttpRequestError})",
                _ => ex.GetType().Name
            };
            if (ex is OperationCanceledException or HttpRequestException or Npgsql.NpgsqlException)
            {
                await InterruptedDeliveryRecovery.RecoverInterruptedAsync(db, candidate.Id, candidate.State);
                return true;
            }
            outcome = new("UNVERIFIED", $"Delivery interrupted: {reason}. Check MES history before retrying. Result ID {candidate.Id}.");
        }
        if (outcome.Persisted) return true;
        await lease.ConfirmAsync();
        // Verification/group discovery is a state machine, not a failure retry:
        // it must advance to the next candidate immediately. Backoff is reserved
        // for unavailable authentication/MES and interrupted sends.
        var retry = outcome.State is "SENT" or "QUEUED" or "VERIFYING_GROUP" or "GROUP_NOT_FOUND" or
            "SENT_PENDING_PROFILE" or "NEEDS_REVIEW" or "WO_FULL" or "EXCLUDED_NG" or "MES_FULL" or "MES_CLOSED"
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
}
