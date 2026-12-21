using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.MES.Services;

internal static class InterruptedDeliveryRecovery
{
    internal static Task<int> RecoverInterruptedAsync(RotorMonitorDbContext db, long resultId, string state) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH evidence AS (
                SELECT mes_attempt_state_name(state) AS stage FROM mes_wo_attempt
                WHERE result_id={resultId} AND state<>mes_attempt_state_code('REJECTED')
            ), recovery AS (
                SELECT CASE
                    WHEN {state}='SENT_PENDING_PROFILE' THEN 'SENT_PENDING_PROFILE'
                    WHEN (SELECT stage FROM evidence) IN ('ACCEPTED','VERIFYING') THEN 'VERIFYING_GROUP'
                    WHEN EXISTS(SELECT FROM evidence) THEN 'UNVERIFIED'
                    WHEN {state}='QUEUED' THEN 'QUEUED'
                    ELSE 'WAITING_PROFILE' END AS target
            )
            UPDATE mes_delivery SET state=mes_delivery_state_code(target),updated_at=now(),
                next_retry_at=CASE WHEN target IN ('QUEUED','WAITING_PROFILE') THEN now()+interval '30 seconds' END,
                detail=CASE WHEN target='UNVERIFIED' THEN 'Delivery interrupted after reservation. Check MES before retrying.'
                    WHEN target IN ('SENT_PENDING_PROFILE','VERIFYING_GROUP') THEN 'Resuming confirmation without a resend.'
                    ELSE 'Delivery interrupted before sending. Waiting to retry.' END
            FROM recovery WHERE result_id={resultId} AND state IN (3,4)
            """, CancellationToken.None);
}
