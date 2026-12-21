using RotorMonitor.Api.Production.Services;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class ModelProfileService
{
    public async Task<object> SendManualAsync(long id, MesTrialStation[] stations, CancellationToken token)
    {
        var result = await db.ProductionResultEvents.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { Wo = x.WorkOrderRecord!.WorkOrderNumber, x.ProcessType }).SingleOrDefaultAsync(token)
            ?? throw new ModelProfileException("Production result not found.", 404);
        var key = $"mes-delivery:{result.Wo}:{result.ProcessType}";
        await using var lease = await DeliveryLease.TryAcquireAsync(db, key, token);
        {
            if (lease == null) throw new ModelProfileException("This WO is being processed. Wait for the current delivery to finish.", 409);
            token = lease.Token;
            await WorkOrderDeliveryPlanService.EnsureManualSendAllowedAsync(db, id, token);
            var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_delivery SET state=mes_delivery_state_code('SENDING'),detail=NULL,attempts=attempts+1,updated_at=now()
                WHERE result_id={id} AND result<>{ProductionResultValueConverter.ToCode("NG")} AND state IN (mes_delivery_state_code('QUEUED'),mes_delivery_state_code('WO_FULL'),mes_delivery_state_code('NEEDS_REVIEW'),mes_delivery_state_code('WAITING_PROFILE'))
                """, token);
            if (claimed != 1) throw new ModelProfileException("This result cannot be sent in its current delivery state.", 409);
            WorkOrderDeliveryPlanService.Outcome outcome;
            try { outcome = await new WorkOrderDeliveryPlanService(db, this).ProcessAsync(id, false, token, stations); }
            catch (ModelProfileException ex)
            {
                var pending = await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM mes_wo_attempt WHERE result_id={id} AND state IN (mes_attempt_state_code('VERIFYING'),mes_attempt_state_code('ACCEPTED'))) AS \"Value\"").SingleAsync(CancellationToken.None);
                outcome = new(pending ? "VERIFYING_GROUP" : "NEEDS_REVIEW", ex.Message);
            }
            catch (Exception) { outcome = new("UNVERIFIED", "Delivery was interrupted. Verify the recorded attempt before retrying."); }
            await lease.ConfirmAsync();
            if (!outcome.Persisted) await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_delivery SET state=mes_delivery_state_code({outcome.State}),detail={outcome.Detail},
                    destination=COALESCE({outcome.Destination}::jsonb,destination),updated_at=now() WHERE result_id={id}
                """, CancellationToken.None);
            var reply = await db.Database.SqlQuery<ManualAttemptReply>($"""
                SELECT http_status AS "Status",response AS "Body" FROM mes_wo_attempt
                WHERE result_id={id} ORDER BY id DESC LIMIT 1
                """).SingleOrDefaultAsync(token);
            return new { status = reply?.Status, body = reply?.Body ?? outcome.Detail,
                state = outcome.State, detail = outcome.Detail, canRetry = outcome.State == "WO_FULL" };
        }

    }

    private sealed record ManualAttemptReply(int? Status, string? Body);
}
