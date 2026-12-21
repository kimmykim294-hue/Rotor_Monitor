using RotorMonitor.Api.Domain;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Production.Services;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class WorkOrderDeliveryPlanService
{
    // Explicit maintenance operation for historical ReviewProbeId rows only.
    // No background scan or automatic replay of settled deliveries.
    public async Task<string> DeliverRecoveredAsync(long id, string wo, string serial, string group,
        bool send, CancellationToken cancellationToken)
    {
        const string process = ProductionProcesses.ActiveBalance;
        await using var lease = await DeliveryLease.TryAcquireAsync(db, $"mes-delivery:{wo}:{process}", cancellationToken)
            ?? throw new ModelProfileException("Order busy.", 409);
        var token = lease.Token;
        var result = await db.ProductionResultEvents.AsNoTracking().Include(x => x.WorkOrderRecord)
            .SingleAsync(x => x.Id == id && x.SerialNumber == serial && x.WorkOrderRecord!.WorkOrderNumber == wo &&
                x.ProcessType == process && x.Result == "PASS" && x.Disposition == "PRODUCTION", token);
        result.PartName = await RotorPartLookup.EffectiveAsync(db, result, token);
        if (RotorPartRules.Classify(result.PartName) is RotorPartKind.Front or RotorPartKind.Rear)
            throw new ModelProfileException("Review shared quota separately.", 409);
        var plan = await FindPlanAsync(wo, process, result.PartNo!, result.LineName!, token)
            ?? throw new ModelProfileException("Missing plan.", 409);
        var attempt = await db.Database.SqlQuery<Attempt>($"""
            SELECT a.id AS "Id",a.route_id AS "RouteId",'UNKNOWN' AS "State",a.http_status AS "HttpStatus",
                a.response AS "Response",a.before_quantity AS "BeforeQuantity"
            FROM mes_delivery d JOIN mes_wo_attempt a ON a.result_id=d.result_id
            JOIN mes_delivery child ON d.destination->>'ReviewProbeId'=child.result_id::text
            JOIN mes_wo_attempt ca ON ca.result_id=child.result_id AND ca.state=mes_attempt_state_code('ACCEPTED')
            JOIN mes_wo_route r ON r.id=ca.route_id AND r.verified AND NOT r.rejected AND r.stop_reason IS NULL
            WHERE d.result_id={id} AND d.wo={wo} AND d.process={ProductionProcessValueConverter.ToCode(process)}
              AND d.state=mes_delivery_state_code('RECOVERED') AND child.state=mes_delivery_state_code('SENT')
              AND d.wo=child.wo AND d.process=child.process AND r.plan_id={plan.Id} AND r.group_name={group}
              AND a.state=mes_attempt_state_code('UNKNOWN') AND a.http_status=200 AND a.dispatch_position=1
              AND a.before_quantity=-1 AND a.verification_checks>={MaxYieldChecks} AND a.recovery_id IS NULL
              AND NOT EXISTS(SELECT FROM mes_wo_attempt WHERE result_id={id} AND id<>a.id)
              AND NOT EXISTS(SELECT FROM mes_failure_visibility WHERE result_id={id} AND restored_at IS NULL)
              AND NOT EXISTS(SELECT FROM mes_delivery_read dup WHERE dup.wo=d.wo AND dup.process={process}
                  AND dup.result_id<>d.result_id AND upper(trim(dup.barcode))=upper(trim({serial})))
            """).SingleAsync(token);
        var routes = await RoutesAsync(plan.Id, token);
        var first = routes.Single(r => r.Id == attempt.RouteId && !r.Verified && r.Group != group);
        var target = routes.Single(r => r.Verified && !r.Rejected);
        if (target.Group != group || DeliveryStateOf(attempt.Response) != "SENT")
            throw new ModelProfileException("Route changed.", 409);
        var order = result.WorkOrderRecord!;
        var history = await profiles.ReadTestHistoryAsync(wo, order.FirstResultAt ?? order.CreatedAt, token);
        var groups = await ReadYieldAsync(result, token);
        var used = await UsedAsync(plan, group, token);
        if (!RecordedPass(history, result, first) || history.Any(x => string.IsNullOrWhiteSpace(x.SerialNumber)) ||
            groups.Count != 1 || groups.GetValueOrDefault(group) != used || used <= 0 ||
            used >= Math.Min(plan.PartTarget, plan.WoTarget) || await UsedAsync(plan, null, token) > plan.PartTarget)
            throw new ModelProfileException($"Check evidence. Expected {used} at {group}, observed {groups.GetValueOrDefault(group)}. No send.", 409);
        await EnsureManualSendAllowedAsync(db, id, token);
        if (!send) return $"Original PASS only at {first.Group}. {target.Group} yield {used}.";
        var trial = new PairedTrial(first, target, new(200, Acknowledgement(attempt.Response)!, false),
            SecondBaseline: checked((int)used));
        await using (var tx = await db.Database.BeginTransactionAsync(token))
        {
            var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_wo_attempt SET state=mes_attempt_state_code('RESERVED'),verification_checks=0,
                    response={trial.Encode()},updated_at=now()
                WHERE id={attempt.Id} AND state=mes_attempt_state_code('UNKNOWN') AND dispatch_position=1
                  AND EXISTS(SELECT FROM mes_delivery WHERE result_id={id} AND state=mes_delivery_state_code('RECOVERED'))
                """, token);
            if (claimed != 1) throw new ModelProfileException("Recovery already claimed.",409);
            await RecordAsync(id, "SENDING", "Delivering original serial to confirmed group.", Destination(plan,target));
            await tx.CommitAsync(token);
        }
        var outcome = await SendSecondAsync(result, plan, attempt.Id, trial, token);
        if (outcome.State == "VERIFYING_GROUP")
        {
            await Task.Delay(1500, token);
            var saved = await db.Database.SqlQuery<string>($"""
                SELECT response AS "Value" FROM mes_wo_attempt WHERE id={attempt.Id} AND state=mes_attempt_state_code('VERIFYING')
                """).SingleAsync(token);
            outcome = await VerifyPairAsync(result, plan, attempt.Id, DecodeTwin(saved), token);
        }
        if (!outcome.Persisted) await RecordAsync(id, outcome.State, outcome.Detail, outcome.Destination ?? Destination(plan,target));
        return outcome.State + " " + outcome.Detail;
    }
}
