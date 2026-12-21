using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class WorkOrderDeliveryPlanService
{
    private enum TraceStatus : short { Confirmed = 1, Pending = 2, Failed = 3 }

    // EventId correlates the first piece across worker restarts. Only allowlisted
    // observations enter JSON, never request bodies, credentials or MES responses.
    private async Task TraceAsync(ProductionResultEvent result, Plan plan, Route? route,
        string kind, TraceStatus status, object observation)
    {
        var tx = db.Database.CurrentTransaction;
        var saved = false;
        try
        {
            if (tx != null)
            {
                await tx.CreateSavepointAsync("route_history");
                saved = true;
            }
            var json = JsonSerializer.Serialize(observation);
            var deduplicate = kind is "ROUTE_LOOKUP" or "REVIEW_REQUIRED" or "YIELD_UNAVAILABLE";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO mes_route_events(plan_id,route_id,trace_id,result_id,event_type,status,details)
                SELECT {plan.Id},{route?.Id}::bigint,{result.EventId},{result.Id},{kind},{(short)status},{json}::jsonb
                WHERE NOT {deduplicate} OR NOT EXISTS (
                    SELECT FROM (SELECT event_type,details FROM mes_route_events WHERE plan_id={plan.Id}
                        ORDER BY id DESC LIMIT 1) last WHERE last.event_type={kind} AND last.details={json}::jsonb)
                """);
            if (saved) await tx!.ReleaseSavepointAsync("route_history");
        }
        catch (Exception ex)
        {
            if (saved) await tx!.RollbackToSavepointAsync("route_history");
            db.GetService<ILoggerFactory>().CreateLogger("MesRouteTrace")
                .LogWarning(ex, "Could not record {Kind} for plan {Plan}", kind, plan.Id);
        }
    }

    private Task TraceReplyAsync(ProductionResultEvent result, Plan plan, Route route,
        ModelProfileService.DeliveryResponse reply, int? baseline, string source)
    {
        var outcome = ModelProfileService.DeliveryState(reply);
        if (outcome == "WAITING_MES_UNLOCK") return Task.CompletedTask;
        return TraceAsync(result, plan, route, "TRIAL_RESPONSE",
            outcome == "SENT" ? TraceStatus.Pending : TraceStatus.Failed,
            new { source, httpStatus = reply.Status, yieldBefore = baseline is >= 0 ? baseline : null,
                reason = outcome == "SENT" ? "AWAITING_YIELD" : outcome });
    }

    private Task TraceYieldAsync(ProductionResultEvent result, Plan plan, Route route, int? before, int? after)
    {
        var grew = after > Math.Max(before ?? 0, 0);
        return TraceAsync(result, plan, route, "YIELD_CHECK", grew ? TraceStatus.Confirmed : TraceStatus.Pending,
            new { metric = result.Result, yieldBefore = before is >= 0 ? before : null, yieldAfter = after,
                reason = grew ? "INCREASED" : after == null ? "NO_QUANTITY" : "NO_INCREASE" });
    }
}
