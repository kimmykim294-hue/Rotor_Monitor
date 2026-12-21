using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.MES.Services;

internal static class MesDispatchGuard
{
    // The update must commit before transport. A stale caller must never mark a
    // winning attempt REJECTED, so conflicts are not preflight validation errors.
    internal static async Task ClaimAsync(RotorMonitorDbContext db, long resultId, long attemptId,
        long routeId, int position, CancellationToken token)
    {
        if (position < 1 || db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null)
            throw new InvalidOperationException("MES dispatch requires an independent committed reservation.");

        var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_wo_attempt a SET dispatch_position={position},updated_at=now()
            FROM mes_wo_route first_route, mes_wo_route target, mes_delivery d
            WHERE a.id={attemptId} AND a.result_id={resultId} AND d.result_id=a.result_id
              AND d.state=mes_delivery_state_code('SENDING')
              AND a.state=mes_attempt_state_code('RESERVED') AND a.dispatch_position={position - 1}
              AND first_route.id=a.route_id AND target.id={routeId} AND target.plan_id=first_route.plan_id
              AND target.stop_reason IS NULL
              AND (({position}=1 AND target.id=a.route_id)
                OR ({position}>1 AND target.id<>a.route_id AND a.response LIKE 'TwinDiscoveryV1:%'))
            """, token);
        if (affected != 1)
            throw new InvalidOperationException("MES dispatch was already claimed or changed. No request sent.");
    }
}
