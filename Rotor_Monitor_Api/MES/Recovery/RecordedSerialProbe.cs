using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Contracts;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class WorkOrderDeliveryPlanService
{
    // Preserve the original UNKNOWN attempt and quota. The original destination
    // durably references the only extra result allowed through its verification gate.
    private sealed record NextPiece(long Id, string Barcode, DateTimeOffset Updated);

    internal Task<string?> ParentGroupAsync(string wo, string process, long id, CancellationToken token) =>
        db.Database.SqlQuery<string>($"""
            SELECT parent.destination->>'Group' AS "Value" FROM mes_delivery parent
            WHERE parent.wo={wo} AND parent.process={ProductionProcessValueConverter.ToCode(process)}
              AND parent.destination->>'ReviewProbeId'={id.ToString()}
            """).SingleOrDefaultAsync(token);

    internal static bool RecordedPass(MesTestDataRow[] rows, ProductionResultEvent original)
    {
        static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
        var hits = rows.Where(x => Same(x.SerialNumber, original.SerialNumber)).ToArray();
        return original.Result == "PASS" && hits.Length == 1 && Same(hits[0].WorkOrder, original.WorkOrderRecord!.WorkOrderNumber)
            && Same(hits[0].LineName, original.LineName) && Same(hits[0].Result, original.Result)
            && Same(hits[0].ModelName, original.WorkOrderRecord.Model)
            && (string.IsNullOrWhiteSpace(hits[0].PartNo) || Same(hits[0].PartNo, original.PartNo));
    }

    private async Task<Outcome> ProbeNextAsync(ProductionResultEvent original, Plan plan, Route first, Attempt previous,
        Route[] alternatives, MesTestDataRow[] history, Dictionary<string,int?> before, CancellationToken token)
    {
        Outcome Hold(string reason) => new("UNVERIFIED", $"Serial recorded in MES. {reason} No resend.", Destination(plan,first));
        if (alternatives.Length != 1 || before.Count != 0 || previous.BeforeQuantity != -1)
            return Hold("No unique alternative with empty group yield. Review route.");
        var route = alternatives.Single();
        var recorded = history.Select(x => x.SerialNumber!.Trim().ToUpperInvariant()).Distinct().ToArray();
        var next = await db.Database.SqlQuery<NextPiece>($"""
            SELECT d.result_id AS "Id",e."SerialNumber" AS "Barcode",d.updated_at AS "Updated"
            FROM mes_delivery d JOIN production_result_events e ON e."Id"=d.result_id
            WHERE d.wo={plan.Wo} AND d.process={ProductionProcessValueConverter.ToCode(plan.Process)}
              AND d.result={ProductionResultValueConverter.ToCode("PASS")} AND e."Disposition"=1
              AND e."WorkOrderRefId"={original.WorkOrderRefId} AND e."ProcessType"=d.process
              AND e."PartNo"={plan.Part} AND e."LineName"={plan.Line} AND btrim(e."SerialNumber")<>''
              AND d.result_id<>{original.Id} AND d.destination IS NULL
              AND (d.state=mes_delivery_state_code('WAITING_PROFILE') AND
                   d.detail LIKE 'Another piece is awaiting MES verification for this WO/part.%'
                   OR d.attempts=0 AND d.state IN (mes_delivery_state_code('QUEUED'),mes_delivery_state_code('WAITING_PROFILE')))
              AND NOT (upper(trim(e."SerialNumber"))=ANY({recorded}))
              AND NOT EXISTS(SELECT FROM mes_wo_attempt a WHERE a.result_id=d.result_id)
              AND NOT EXISTS(SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL)
              AND NOT EXISTS(SELECT FROM mes_delivery_read dup WHERE dup.wo=d.wo AND dup.process={plan.Process}
                  AND dup.result_id<>d.result_id AND upper(trim(dup.barcode))=upper(trim(e."SerialNumber")))
            ORDER BY d.received_at,d.result_id LIMIT 1
            """).SingleOrDefaultAsync(token);
        if (next == null) return Hold("Waiting for an untouched PASS on the same WO, part, process and line.");
        var piece = await db.ProductionResultEvents.AsNoTracking().Include(x=>x.WorkOrderRecord)
            .SingleAsync(x=>x.Id==next.Id,token);
        piece.PartName = await RotorPartLookup.EffectiveAsync(db,piece,token);
        if (piece.Result != "PASS" || piece.SerialNumber != next.Barcode ||
            RotorPartRules.Classify(piece.PartName) != RotorPartRules.Classify(original.PartName))
            return Hold("Candidate identity or rotor side changed.");
        if ((await ReadYieldAsync(piece,token)).Count != 0)
            return Hold("Yield changed before the new trial. Recheck the recorded serial.");

        var destination = Destination(plan,route);
        long attempt;
        await using (var tx = await db.Database.BeginTransactionAsync(token))
        {
            // Another waiting barcode may already have been recorded outside this
            // worker. Never release it together with the untouched backlog.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_delivery d SET state=mes_delivery_state_code('NEEDS_REVIEW'),next_retry_at=NULL,
                    detail='Barcode already recorded in MES. Verify history before release.',updated_at=now()
                FROM production_result_events e WHERE e."Id"=d.result_id AND d.wo={plan.Wo}
                  AND d.process={ProductionProcessValueConverter.ToCode(plan.Process)}
                  AND e."PartNo"={plan.Part} AND e."LineName"={plan.Line} AND d.destination IS NULL
                  AND d.state IN (mes_delivery_state_code('WAITING_PROFILE'),mes_delivery_state_code('QUEUED'))
                  AND upper(trim(e."SerialNumber"))=ANY({recorded})
                  AND NOT EXISTS(SELECT FROM mes_wo_attempt a WHERE a.result_id=d.result_id)
                """,token);
            var linked = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_delivery SET destination=destination || jsonb_build_object('ReviewProbeId',{next.Id}),
                    detail={ $"Serial recorded in MES. Held without resend. Testing {next.Barcode} at {route.Group}." },
                    updated_at=now(),next_retry_at=now()+interval '5 minutes'
                WHERE result_id={original.Id} AND state=mes_delivery_state_code('UNVERIFIED')
                  AND NOT (destination ? 'ReviewProbeId')
                  AND NOT EXISTS(SELECT FROM mes_delivery_locks WHERE wo={plan.Wo} AND process={ProductionProcessValueConverter.ToCode(plan.Process)})
                """,token);
            if (linked != 1) throw new ModelProfileException("A trial was already linked or the order is locked.",409);
            var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_delivery SET state=mes_delivery_state_code('SENDING'),attempts=attempts+1,updated_at=now(),
                    next_retry_at=NULL,detail='One fresh serial for alternate group verification.',
                    destination={destination}::jsonb
                WHERE result_id={next.Id} AND updated_at={next.Updated} AND destination IS NULL
                  AND state IN (mes_delivery_state_code('QUEUED'),mes_delivery_state_code('WAITING_PROFILE'))
                  AND NOT EXISTS(SELECT FROM mes_wo_attempt WHERE result_id={next.Id})
                """,token);
            if (claimed != 1) throw new ModelProfileException("The selected piece changed. No trial sent.",409);
            attempt = (await db.Database.SqlQuery<long>($"""
                INSERT INTO mes_wo_attempt(result_id,route_id,state,before_quantity)
                VALUES({next.Id},{route.Id},mes_attempt_state_code('RESERVED'),-1) RETURNING id AS "Value"
                """).ToListAsync(token)).Single();
            await tx.CommitAsync(token);
        }

        ModelProfileService.DeliveryResponse reply;
        try { reply = await profiles.SendTrialAsync(next.Id, Station(plan,route), attempt, route.Id, token); }
        catch (ModelProfileException ex)
        {
            await AttemptStateAsync(attempt,"REJECTED",null,"Preflight rejected before sending.");
            await RecordAsync(next.Id,"NEEDS_REVIEW",ex.Message,destination);
            return new("UNVERIFIED",ex.Message) { Persisted=true };
        }
        var state = ModelProfileService.DeliveryState(reply);
        if (state == "WAITING_MES_UNLOCK")
            return await ParkLockedAsync(next.Id,attempt,reply,plan.Wo,next.Barcode);
        if (state is "MES_FULL" or "MES_CLOSED")
            return await StopGroupAsync(piece,plan,route,attempt,state,reply);
        if (state != "SENT")
        {
            var rejected = reply.Status is 400 or 422;
            await AttemptStateAsync(attempt,rejected ? "REJECTED" : "UNKNOWN",reply.Status,reply.Body);
            if (rejected) await new RotorQuotaService(db).FinishAsync(plan.Wo,next.Barcode,"full");
            await RecordAsync(next.Id,rejected ? "NEEDS_REVIEW" : "UNVERIFIED",
                $"Alternate trial at {route.Group} did not confirm delivery. No further piece will be tried.",destination);
        }
        else
        {
            await AttemptStateAsync(attempt,"VERIFYING",reply.Status,reply.Body);
            await RecordAsync(next.Id,"VERIFYING_GROUP",$"Waiting for {route.Group} yield for the alternate serial.",destination);
        }
        return new("UNVERIFIED",$"Original held. Check {next.Barcode} at {route.Group}.") { Persisted=true };
    }
}
