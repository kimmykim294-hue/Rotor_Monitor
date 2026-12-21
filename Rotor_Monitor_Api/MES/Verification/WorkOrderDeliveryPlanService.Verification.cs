using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class WorkOrderDeliveryPlanService
{
    private async Task<Outcome> VerifyAsync(long id, ProductionResultEvent result, Plan plan, Route route, Attempt attempt, CancellationToken token)
    {
        var body = attempt.Response?.StartsWith(ProfilePrefix, StringComparison.Ordinal) == true
            ? attempt.Response[ProfilePrefix.Length..] : attempt.Response;
        await RecordAsync(id, "VERIFYING_GROUP", $"HTTP {attempt.HttpStatus}: {body}. Checking the group quantity in /mes/get-mo-pass-yield.", Destination(plan, route));
        var recovery = await db.Database.SqlQuery<long?>($"""
            SELECT recovery_id AS "Value" FROM mes_wo_attempt WHERE id={attempt.Id}
            """).SingleAsync(token);
        Dictionary<string, int?> groups;
        try { groups = await ReadYieldAsync(result, token); }
        catch (Exception ex) when (ex is ModelProfileException or HttpRequestException or OperationCanceledException)
        {
            await TraceAsync(result, plan, route, "YIELD_UNAVAILABLE", TraceStatus.Pending, new { reason = "CHECK_PENDING" });
            return new("VERIFYING_GROUP", $"MES yield verification is pending: {ex.Message} No resend has been made.", Destination(plan, route));
        }
        await TraceYieldAsync(result, plan, route, attempt.BeforeQuantity, groups.GetValueOrDefault(route.Group));
        var parentGroup = await ParentGroupAsync(plan.Wo, plan.Process, id, token);
        var alternate = parentGroup != null;
        if (alternate && (groups.Keys.Any(g => !g.Equals(route.Group,StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(parentGroup, route.Group, StringComparison.OrdinalIgnoreCase)))
        {
            await AttemptStateAsync(attempt.Id,"UNKNOWN",attempt.HttpStatus,attempt.Response);
            return new("UNVERIFIED","Conflicting yield during alternate trial. Review both serials. No resend.",Destination(plan,route));
        }
        // Count only successful history reads. A missing aggregate can lag behind the write.
        if (!groups.TryGetValue(route.Group, out var current) ||
            !(current > Math.Max(0, attempt.BeforeQuantity ?? 0)))
        {
            var checks = (await db.Database.SqlQuery<int>($"""
                UPDATE mes_wo_attempt SET verification_checks=verification_checks+1
                WHERE id={attempt.Id} RETURNING verification_checks AS "Value"
                """).ToListAsync(token)).Single();
            if (checks < MaxYieldChecks)
                return new("VERIFYING_GROUP", $"Waiting for {route.Group} in MES yield ({checks}/{MaxYieldChecks}).", Destination(plan, route));

            if (!alternate && !recovery.HasValue && attempt.HttpStatus == 200 &&
                ModelProfileService.DeliveryState(new(200, body ?? "", false)) == "SENT")
                return await DiscoverAlternativesAsync(result, plan, route, attempt, groups, token);
            await AttemptStateAsync(attempt.Id, "UNKNOWN", attempt.HttpStatus, attempt.Response);
            await TraceAsync(result, plan, route, "REVIEW_REQUIRED", TraceStatus.Failed, new { reason = "YIELD_NOT_CONFIRMED", checks });
            if (alternate) return new("UNVERIFIED",$"Alternate serial did not increase {route.Group} after {checks} checks. No further piece will be tried.", Destination(plan,route));
            return new("UNVERIFIED", $"MES acknowledged {result.SerialNumber}, but /mes/get-mo-pass-yield did not confirm an increase for {route.Group} after {checks} checks. No resend.", Destination(plan, route));
        }
        if (recovery.HasValue)
        {
            var wo = result.WorkOrderRecord!;
            var recorded = await RouteRecoveryService.RecordedBarcodesAsync(profiles, plan, wo.FirstResultAt ?? wo.CreatedAt, token);
            await SaveProfileAsync(result, plan, route, token, recovery.Value, recorded);
            await new RotorQuotaService(db).FinishAsync(plan.Wo, result.SerialNumber, "accepted");
            return new("SENT", $"MES yield confirmed {route.Group}. Model profile updated.", Destination(plan, route)) { Persisted = true };
        }
        return await ConfirmRouteAsync(result, plan, route, attempt, token);
    }

    private async Task<Outcome> ConfirmRouteAsync(ProductionResultEvent result, Plan plan, Route route,
        Attempt attempt, CancellationToken token)
    {
        await using (var tx = await db.Database.BeginTransactionAsync(token))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE mes_wo_route SET verified=true WHERE id={route.Id}", token);
            await AttemptStateAsync(attempt.Id, "ACCEPTED", attempt.HttpStatus, attempt.Response);
            await tx.CommitAsync(token);
        }
        await new RotorQuotaService(db).FinishAsync(plan.Wo, result.SerialNumber, "accepted");
        await SaveProfileAsync(result, plan, route, token);
        return new("SENT", $"Group {route.Group} confirmed in MES yield. HTTP {attempt.HttpStatus}: {attempt.Response}", Destination(plan, route));
    }
}
