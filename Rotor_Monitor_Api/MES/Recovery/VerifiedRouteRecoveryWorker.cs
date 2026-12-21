using RotorMonitor.Api.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.MES.Services;

// Independent of the dispatch lanes: a slow barcode lookup cannot block normal delivery.
// Only a later, yield-confirmed delivery on this exact WO/part/process/line can revive a route failure.
public sealed class VerifiedRouteRecoveryWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<VerifiedRouteRecoveryWorker> logger, MesTraffic? traffic = null) : BackgroundService
{
    private readonly Dictionary<string, DateTimeOffset> deferred = new();
    private long lastReviewedId;
    private sealed record Candidate(long Id, string Wo, short Process, DateTimeOffset Updated, DateTimeOffset HistoryStart,
        string Barcode, long PlanId, long RouteId, string Line, string Section, string Group, string Station);

    private const string Eligible = """
        SELECT d.result_id AS "Id",d.wo AS "Wo",d.process AS "Process",d.updated_at AS "Updated",
            LEAST(w."FirstResultAt",w."CreatedAt",d.received_at) AS "HistoryStart",e."SerialNumber" AS "Barcode",p.id AS "PlanId",
            r.id AS "RouteId",p.line AS "Line",r.section AS "Section",r.group_name AS "Group",r.station AS "Station"
        FROM mes_delivery d
        JOIN production_result_events e ON e."Id"=d.result_id
        JOIN work_orders w ON w."Id"=e."WorkOrderRefId" AND w."WorkOrderNumber"=d.wo
        JOIN mes_wo_plan p ON p.work_order_id=w."Id" AND p.process=d.process
            AND p.part=e."PartNo" AND p.line=e."LineName"
        JOIN mes_wo_route r ON r.plan_id=p.id AND r.verified AND NOT r.rejected AND r.stop_reason IS NULL
        JOIN mes_group_catalog c ON c."GroupName"=r.group_name AND c."ProcessType"=d.process AND c."Status"=2
        WHERE d.state=mes_delivery_state_code('NEEDS_REVIEW') AND d.next_retry_at IS NULL
          AND d.result IN (1,2) AND e."Disposition"=1 AND e."ProcessType"=d.process
          AND btrim(e."SerialNumber")<>'' AND btrim(p.part)<>'' AND btrim(p.line)<>''
          AND btrim(r.section)<>'' AND btrim(r.station)<>''
          AND (d.detail LIKE 'No active catalog group with a usable station on %'
            OR d.detail='No eligible destination remains in the saved delivery plan.'
            OR d.detail LIKE 'Group % is absent from /mes/get-mo-pass-yield. No piece sent.'
            OR d.detail='No confirmed destination with remaining quota. Review line groups and retry; no successful quantity was counted.')
          AND NOT EXISTS (SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL)
          AND NOT EXISTS (SELECT FROM mes_delivery_locks l WHERE l.wo=d.wo AND l.process=d.process)
          AND NOT EXISTS (SELECT FROM mes_wo_route other WHERE other.plan_id=p.id AND other.id<>r.id
              AND other.verified AND NOT other.rejected AND other.stop_reason IS NULL)
          AND NOT EXISTS (SELECT FROM mes_wo_plan sibling JOIN mes_wo_route closed ON closed.plan_id=sibling.id
              WHERE sibling.work_order_id=p.work_order_id AND sibling.process=p.process
                AND upper(trim(sibling.part))=upper(trim(p.part)) AND closed.group_name=r.group_name
                AND closed.stop_reason IS NOT NULL)
          AND NOT EXISTS (SELECT FROM mes_usage_count u WHERE u.wo=d.wo AND u.process=d.process
              AND u.part=p.part AND u.group_name='' AND u.qty>=p.part_target)
          AND EXISTS (SELECT FROM mes_wo_attempt a WHERE a.result_id=d.result_id)
          AND NOT EXISTS (SELECT FROM mes_wo_attempt a JOIN mes_wo_route old_route ON old_route.id=a.route_id
              WHERE a.result_id=d.result_id AND (old_route.plan_id<>p.id
                OR a.state<>mes_attempt_state_code('REJECTED') OR a.http_status IS NULL
                OR a.http_status NOT IN (400,422) OR btrim(coalesce(a.response,''))=''
                OR a.response LIKE 'TwinDiscoveryV1:%' OR a.recovery_id IS NOT NULL
                OR NOT (a.response ILIKE ANY (ARRAY['%MO IS NOT INLINE OR CLOSED%', '%invalid group%',
                    '%invalid station%', '%group unavailable%', '%group not found%', '%station not found%']))))
          AND NOT EXISTS (SELECT FROM mes_delivery_history h WHERE h.result_id=d.result_id AND h.state IN
                (mes_delivery_state_code('VERIFYING_GROUP'),mes_delivery_state_code('SENT_PENDING_PROFILE'),
                 mes_delivery_state_code('SENT'),mes_delivery_state_code('UNVERIFIED')))
          AND EXISTS (SELECT FROM mes_wo_attempt proof JOIN mes_delivery sent ON sent.result_id=proof.result_id
              WHERE proof.route_id=r.id AND proof.state=mes_attempt_state_code('ACCEPTED')
                AND proof.before_quantity IS NOT NULL AND proof.updated_at>d.updated_at
                AND sent.state=mes_delivery_state_code('SENT') AND sent.wo=d.wo AND sent.process=d.process
                AND sent.destination->>'Line'=p.line AND sent.destination->>'Group'=r.group_name
                AND sent.destination->>'Station'=r.station AND sent.destination->>'Section'=r.section)
          AND NOT EXISTS (SELECT FROM mes_delivery_read dup WHERE dup.wo=d.wo AND dup.process=
              CASE d.process WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END
              AND dup.result_id<>d.result_id AND upper(trim(dup.barcode))=upper(trim(e."SerialNumber")))
        """;

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        await scopes.WaitForSchemaAsync(token);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        try
        {
            do
            {
                if (traffic?.Paused == true) continue;
                try
                {
                    await using var reviewScope = scopes.CreateWorkerAsyncScope();
                    var provider = reviewScope.ServiceProvider;
                    await new WorkOrderDeliveryPlanService(provider.GetRequiredService<RotorMonitorDbContext>(),
                        provider.GetRequiredService<ModelProfileService>()).ReviewDueAsync(token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                { logger.LogWarning(ex, "Serial review deferred. No replay of an uncertain send."); }
                try { await RunOnceAsync(token); }
                catch (Exception ex) when (!token.IsCancellationRequested)
                { logger.LogWarning(ex, "Verified route review deferred. No automatic resend on missing evidence."); }
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public async Task<int> RunOnceAsync(CancellationToken token)
    {
        if (traffic?.Paused == true) return 0;
        var now = clock.GetUtcNow();
        foreach (var key in deferred.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToArray())
            deferred.Remove(key);

        await using var scope = scopes.CreateWorkerAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
        var profiles = scope.ServiceProvider.GetRequiredService<ModelProfileService>();
        // Bound each pass to one WO/process. No open database transaction during MES calls.
        var candidates = await db.Database.SqlQueryRaw<Candidate>(Eligible + " " + """
              AND NOT (d.wo=ANY({0}))
            ORDER BY (d.result_id<={1}),d.result_id LIMIT 100
            """, deferred.Keys.ToArray(), lastReviewedId).ToArrayAsync(token);
        if (candidates.Length == 0) return 0;
        var head = candidates[0];
        // Rotate past a batch even if all its serials have already been recorded in MES.
        var batch = candidates.TakeWhile(c => c.Wo == head.Wo && c.Process == head.Process).ToArray();
        lastReviewedId = batch[^1].Id;
        deferred[head.Wo] = now.AddMinutes(5);

        // This endpoint only excludes serials that may already exist. It cannot verify a group.
        var rows = await profiles.ReadTestHistoryAsync(head.Wo, batch.Min(c => c.HistoryStart), token);
        if (rows.Any(x => string.IsNullOrWhiteSpace(x.SerialNumber))) return 0;
        var recorded = rows.Select(x => x.SerialNumber!.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pending = batch.Where(c => !recorded.Contains(c.Barcode.Trim())).ToDictionary(c => c.Id);
        if (pending.Count == 0) return 0;

        await using var tx = await db.Database.BeginTransactionAsync(token);
        var lockKey = $"mes-delivery:{head.Wo}:{ProductionProcessValueConverter.FromCode(head.Process)}";
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_xact_lock(hashtextextended({lockKey},0)) AS "Value"
            """).SingleAsync(token))
        {
            deferred.Remove(head.Wo);
            return 0;
        }
        // Re-read the complete predicate after taking the same lock as manual recovery,
        // hide/restore, barcode reconciliation and the sender. Never use a stale snapshot.
        var current = await db.Database.SqlQueryRaw<Candidate>(Eligible +
            " AND d.result_id=ANY({0}) FOR UPDATE OF d,r", (object)pending.Keys.ToArray()).ToArrayAsync(token);
        var ready = current.Where(c => pending.TryGetValue(c.Id, out var original) && c == original).ToArray();
        if (ready.Length == 0) return 0;
        var ids = ready.Select(c => c.Id).ToArray();
        var destinations = ready.Select(c => System.Text.Json.JsonSerializer.Serialize(
            new MesTrialStation(c.Line, c.Section, c.Group, c.Station))).ToArray();
        var queued = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery d SET state=mes_delivery_state_code('QUEUED'),
                detail='Previously rejected piece. Verified route found. Awaiting hourly delivery.',
                destination=q.destination::jsonb,updated_at=now(),next_retry_at=NULL
            FROM unnest({ids}::bigint[],{destinations}::text[]) q(id,destination)
            WHERE d.result_id=q.id AND d.state=mes_delivery_state_code('NEEDS_REVIEW')
              AND d.next_retry_at IS NULL
            """, token);
        await tx.CommitAsync(token);
        if (queued > 0)
        {
            deferred.Remove(head.Wo);
            logger.LogInformation("Queued {Count} previously rejected pieces on verified routes for WO {WorkOrder}", queued, head.Wo);
        }
        return queued;
    }
}
