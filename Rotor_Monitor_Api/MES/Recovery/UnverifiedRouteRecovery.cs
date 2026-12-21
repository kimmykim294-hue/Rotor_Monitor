using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class WorkOrderDeliveryPlanService
{
    private sealed record PendingReview(long Id, string Wo, string Process, DateTimeOffset Updated, string? Detail);

    // Claim one due recheck across all instances. This does not reserve a send.
    public async Task ReviewDueAsync(CancellationToken token)
    {
        var due = (await db.Database.SqlQueryRaw<PendingReview>("""
            WITH candidate AS (
                SELECT d.result_id FROM mes_delivery d
                WHERE d.state=mes_delivery_state_code('UNVERIFIED') AND d.result IN (1,2)
                  AND (d.next_retry_at IS NULL OR d.next_retry_at<=now())
                  AND NOT coalesce(d.destination ? 'ReviewProbeId',false)
                  AND NOT EXISTS (SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL)
                  AND NOT EXISTS (SELECT FROM mes_delivery_locks l WHERE l.wo=d.wo AND l.process=d.process)
                  AND EXISTS (SELECT FROM mes_wo_attempt a WHERE a.result_id=d.result_id AND
                      a.state=mes_attempt_state_code('UNKNOWN') AND a.recovery_id IS NULL AND
                      (a.http_status=200 OR a.response LIKE 'TwinDiscoveryV1:%'))
                ORDER BY coalesce(d.next_retry_at,d.updated_at),d.result_id LIMIT 1 FOR UPDATE SKIP LOCKED
            )
            UPDATE mes_delivery d SET next_retry_at=now()+interval '5 minutes' FROM candidate c
            WHERE d.result_id=c.result_id
            RETURNING d.result_id AS "Id",d.wo AS "Wo",d.updated_at AS "Updated",d.detail AS "Detail",
                CASE d.process WHEN 1 THEN 'ACTIVE_BALANCE' WHEN 2 THEN 'AUTO_INSERT_MAGNET_RUBBER' END AS "Process"
            """).ToListAsync(token)).SingleOrDefault();
        if (due == null) return;
        var check = await new MesDeliveryRecheckService(db, profiles)
            .RunAsync(token, due.Wo, resultId: due.Id, expected: due.Updated);
        if (check.Total != 1 || check.Confirmed != 0 || check.Skipped != 0 || check.Errors.Length != 0 ||
            check.SerialHistory == null || check.SerialHistory.Any(row=>string.IsNullOrWhiteSpace(row.SerialNumber))) return;
        if (due.Detail is not { } detail ||
            !(detail.StartsWith("MES acknowledged ", StringComparison.Ordinal) ||
              detail.StartsWith("Profile yield did not increase.", StringComparison.Ordinal) ||
              detail.StartsWith("Serial recorded in MES.", StringComparison.Ordinal) ||
              detail.StartsWith("Barcode present or incomplete", StringComparison.Ordinal))) return;

        // Older releases did not persist ProfileTrialV1. Only a complete single ACK
        // with all three successful yield reads can start a distinct trial.
        var key = $"mes-delivery:{due.Wo}:{due.Process}";
        await using var lease = await DeliveryLease.TryAcquireAsync(db, key, token);
        if (lease == null) return;
        await ResumeDiscoveryAsync(due.Id, due.Updated, null, lease.Token, check.SerialHistory);
    }

    // Called under the same WO/process session lock by the scheduler and manual route review.
    internal async Task<Outcome> ResumeDiscoveryAsync(long id, DateTimeOffset expected, MesTrialStation? station, CancellationToken token,
        RotorMonitor.Api.Contracts.MesTestDataRow[]? checkedHistory = null)
    {
        var result = await db.ProductionResultEvents.AsNoTracking().Include(x => x.WorkOrderRecord)
            .SingleAsync(x => x.Id == id, token);
        var wo = result.WorkOrderRecord!;
        var plan = await FindPlanAsync(wo.WorkOrderNumber, result.ProcessType, result.PartNo!, result.LineName!, token);
        if (plan == null || result.Disposition != "PRODUCTION" || result.Result is not ("PASS" or "FAIL") ||
            string.IsNullOrWhiteSpace(result.SerialNumber))
            throw new ModelProfileException("No eligible production plan.", 409);
        var attempt = await db.Database.SqlQuery<Attempt>($"""
            SELECT a.id AS "Id",a.route_id AS "RouteId",'UNKNOWN' AS "State",a.http_status AS "HttpStatus",
                a.response AS "Response",a.before_quantity AS "BeforeQuantity"
            FROM mes_wo_attempt a JOIN mes_delivery d ON d.result_id=a.result_id JOIN mes_wo_route r ON r.id=a.route_id
            WHERE d.result_id={id} AND d.updated_at={expected} AND d.state=mes_delivery_state_code('UNVERIFIED')
              AND d.wo={plan.Wo} AND d.process={ProductionProcessValueConverter.ToCode(plan.Process)}
              AND a.state=mes_attempt_state_code('UNKNOWN') AND a.http_status=200 AND a.recovery_id IS NULL
              AND a.verification_checks>={MaxYieldChecks} AND a.before_quantity>=-1
              AND r.plan_id={plan.Id} AND r.stop_reason IS NULL AND NOT r.verified
              AND NOT (d.destination ? 'ReviewProbeId')
              AND NOT EXISTS(SELECT FROM mes_delivery parent WHERE parent.wo=d.wo AND parent.process=d.process
                  AND parent.destination->>'ReviewProbeId'=d.result_id::text)
              AND r.group_name=d.destination->>'Group' AND r.station=d.destination->>'Station'
              AND r.section=d.destination->>'Section' AND d.destination->>'Line'={plan.Line}
              AND NOT EXISTS(SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL)
              AND NOT EXISTS(SELECT FROM mes_delivery_locks l WHERE l.wo=d.wo AND l.process=d.process)
              AND NOT EXISTS(SELECT FROM mes_wo_attempt b JOIN mes_delivery o ON o.result_id=b.result_id
                  WHERE o.wo=d.wo AND o.process=d.process AND b.id<>a.id AND
                  (b.state IN (mes_attempt_state_code('RESERVED'),mes_attempt_state_code('UNKNOWN'),mes_attempt_state_code('VERIFYING'))
                    OR (b.result_id=d.result_id AND (b.state<>mes_attempt_state_code('REJECTED') OR b.http_status=200))))
              AND NOT EXISTS(SELECT FROM mes_delivery_read dup WHERE dup.wo=d.wo AND dup.process={plan.Process}
                  AND dup.result_id<>d.result_id AND upper(trim(dup.barcode))=upper(trim({result.SerialNumber})))
              AND NOT EXISTS(SELECT FROM mes_wo_route v WHERE v.plan_id=r.plan_id AND v.verified AND NOT v.rejected)
            """).SingleOrDefaultAsync(token);
        if (attempt == null || DeliveryStateOf(attempt.Response) != "SENT")
            throw new ModelProfileException("The trial changed or needs barcode verification. No piece sent.", 409);
        var first = (await RoutesAsync(plan.Id, token)).Single(r => r.Id == attempt.RouteId);
        result.PartName = await RotorPartLookup.EffectiveAsync(db, result, token);
        var groups = await ReadYieldAsync(result, token);
        if (groups.GetValueOrDefault(first.Group, -1) != attempt.BeforeQuantity)
            return new("UNVERIFIED", "Original group yield changed. Recheck the serial without resending.");
        var outcome = await DiscoverAlternativesAsync(result, plan, first, attempt, groups, token, station, checkedHistory);
        if (!outcome.Persisted)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_delivery SET state=mes_delivery_state_code({outcome.State}),detail={outcome.Detail},
                    destination=coalesce({outcome.Destination}::jsonb,destination),updated_at=now(),
                    next_retry_at=CASE WHEN {outcome.State}='UNVERIFIED' THEN now()+interval '5 minutes' END
                WHERE result_id={id} AND state IN (mes_delivery_state_code('SENDING'),mes_delivery_state_code('VERIFYING_GROUP'),
                    mes_delivery_state_code('UNVERIFIED'))
                """, CancellationToken.None);
        return outcome;
    }

    internal static string DeliveryStateOf(string? response) =>
        ModelProfileService.DeliveryState(new(200, Acknowledgement(response) ?? "", false));
}
