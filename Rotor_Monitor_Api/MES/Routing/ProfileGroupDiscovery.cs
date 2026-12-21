using RotorMonitor.Api.Production.Services;
using RotorMonitor.Api.Data;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class WorkOrderDeliveryPlanService
{
    private const string ProfilePrefix = "ProfileTrialV1:";

    private Task<bool> WasProfileRouteAsync(long routeId, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM mes_wo_attempt WHERE route_id={routeId}
                AND state=mes_attempt_state_code('ACCEPTED') AND response LIKE {ProfilePrefix + "%"}) AS "Value"
            """).SingleAsync(token);

    private async Task<MesTrialStation?> TryProfileStationAsync(ProductionResultEvent result, Plan plan,
        Dictionary<string, int?> yield, HashSet<string> allowed, bool twin, CancellationToken token)
    {
        // A sibling F/R route may appear in the same WO. Mixing split and
        // shared groups, or multiple possible stages, needs full discovery.
        var matches = yield.Keys.Where(allowed.Contains).ToArray();
        if (matches.Length != 1 || yield[matches[0]] is not >= 0 ||
            (twin && yield.Keys.Any(RotorPartRules.IsSplit) && yield.Keys.Any(g => !RotorPartRules.IsSplit(g))))
            return null;

        var routes = await db.ModelProfileRoutes.AsNoTracking()
            .Where(r => r.ModelProfile!.ModelName == result.WorkOrderRecord!.Model &&
                r.ModelProfile.ProcessType == plan.Process && r.ModelProfile.Status == "CONFIRMED" &&
                r.IsActive && r.PartNoCondition == plan.Part && r.LineName == plan.Line)
            .ToListAsync(token);
        var stations = routes.Where(r => r.GroupName.Equals(matches[0], StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(r.SectionName) && !string.IsNullOrWhiteSpace(r.StationName))
            .Select(r => new MesTrialStation(plan.Line, r.SectionName!, r.GroupName, r.StationName!))
            .Distinct().ToArray();
        if (stations.Length != 1) return null;

        var station = stations[0];
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO mes_wo_route(plan_id,group_name,section,station,ordinal)
            SELECT {plan.Id},{station.Group},{station.Section},{station.Station},1
            WHERE NOT EXISTS (SELECT FROM mes_wo_route WHERE plan_id={plan.Id})
            ON CONFLICT DO NOTHING
            """, token);
        return inserted == 1 ? station : null;
    }

    internal static string? Acknowledgement(string? response) =>
        response?.StartsWith(ProfilePrefix, StringComparison.Ordinal) == true ? response[ProfilePrefix.Length..] : response;

    // An acknowledged trial from a profile, line discovery or an earlier release uses
    // the same shortlist. Numbered stages advance on Full, never on a silent ACK.
    private async Task<Outcome> DiscoverAlternativesAsync(ProductionResultEvent result, Plan plan,
        Route first, Attempt attempt, Dictionary<string, int?> groups, CancellationToken token,
        MesTrialStation? selected = null, RotorMonitor.Api.Contracts.MesTestDataRow[]? checkedHistory = null)
    {
        bool legacy = attempt.State == "UNKNOWN";
        async Task<Outcome> Hold(string reason)
        {
            await TraceAsync(result, plan, first, "REVIEW_REQUIRED", TraceStatus.Failed, new { reason });
            if (!legacy) await AttemptStateAsync(attempt.Id, "UNKNOWN", attempt.HttpStatus, attempt.Response);
            return new("UNVERIFIED", reason + " No resend.", Destination(plan, first));
        }

        var id = result.Id;
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM mes_delivery_locks WHERE wo={plan.Wo}
                AND process={ProductionProcessValueConverter.ToCode(plan.Process)}) AS "Value"
            """).SingleAsync(token))
            return await Hold("Order locked during verification.");

        var available = await RefreshRoutesAsync(id, result, plan, groups.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), token);
        var excluded = await db.Database.SqlQuery<string>($"""
            SELECT DISTINCT r.group_name AS "Value" FROM mes_wo_route r JOIN mes_wo_plan p ON p.id=r.plan_id
            WHERE p.work_order_id={result.WorkOrderRefId} AND p.process={ProductionProcessValueConverter.ToCode(plan.Process)}
              AND upper(trim(p.part))={PartTargetProgress.Normalize(plan.Part)}
              AND (r.stop_reason IS NOT NULL OR EXISTS(SELECT FROM mes_wo_attempt a WHERE a.result_id={id} AND a.route_id=r.id))
            """).ToArrayAsync(token);
        var tried = excluded.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = (await RoutesAsync(plan.Id, token)).Where(r => !r.Rejected && !r.Verified &&
            !tried.Contains(r.Group) && available.Contains(Station(plan, r))).ToArray();
        var alternatives = new List<Route>();
        var stage = RotorSequence(first.Group) == int.MaxValue
            ? candidates.Select(r => RotorSequence(r.Group)).DefaultIfEmpty(int.MaxValue).Min() : int.MaxValue;
        foreach (var r in candidates.OrderByDescending(r => groups.ContainsKey(r.Group)))
        {
            if (RotorSequence(r.Group) != int.MaxValue && RotorSequence(r.Group) != stage) continue;
            if (selected != null && Station(plan, r) != selected) continue;
            if (await UsedAsync(plan, r.Group, token) < Math.Min(plan.PartTarget, plan.WoTarget))
                alternatives.Add(r);
        }
        if (selected != null && alternatives.Count == 0)
            throw new ModelProfileException("The selected group has already been attempted or is no longer eligible.", 409);
        if (alternatives.Count == 0 || await UsedAsync(plan, null, token) >= plan.PartTarget)
            return await Hold($"No yield increase for {first.Group}. No untried eligible group with remaining quota.");

        var side = RotorPartRules.Classify(result.PartName);
        if (plan.Process == ProductionProcesses.ActiveBalance && (side is RotorPartKind.Front or RotorPartKind.Rear) &&
            alternatives.Any(r => !RotorPartRules.IsSplit(r.Group)))
            await EnsureSharedQuotaAsync(plan, result, token);

        // A PASS at the first station permits the same serial at one distinct group.
        var wo = result.WorkOrderRecord!;
        var history = checkedHistory ?? await profiles.ReadTestHistoryAsync(plan.Wo, wo.FirstResultAt ?? wo.CreatedAt, token);
        if (history.Any(row => string.IsNullOrWhiteSpace(row.SerialNumber)))
            return await Hold("Barcode present or incomplete MES history. Verify this serial before continuing.");
        var recorded = history.Any(row => string.Equals(row.SerialNumber?.Trim(), result.SerialNumber.Trim(), StringComparison.OrdinalIgnoreCase));
        if (recorded && (selected != null || alternatives.Count != 1 ||
            groups.Keys.Any(group => !group.Equals(first.Group, StringComparison.OrdinalIgnoreCase)) ||
            attempt.BeforeQuantity is null or < -1 || !RecordedPass(history, result, first)))
            return await Hold("Barcode present or incomplete MES history. Verify this serial before continuing.");
        var latest = await ReadYieldAsync(result, token);
        await TraceYieldAsync(result, plan, first, attempt.BeforeQuantity, latest.GetValueOrDefault(first.Group));
        if (latest.TryGetValue(first.Group, out var current) && current > Math.Max(0, attempt.BeforeQuantity!.Value))
            return legacy ? await Hold("Yield changed. Check the original barcode.") :
                await ConfirmRouteAsync(result, plan, first, attempt, token);
        if (latest.GetValueOrDefault(first.Group, -1) != attempt.BeforeQuantity ||
            groups.Count != latest.Count || groups.Any(g => !latest.TryGetValue(g.Key, out var n) || n != g.Value) ||
            alternatives.Any(r => latest.TryGetValue(r.Group, out var n) && n is not >= 0))
            return await Hold("Yield changed during discovery or the baseline is unavailable.");

        var probes = alternatives.Select(r => new Probe(r, latest.GetValueOrDefault(r.Group) ?? 0)).ToArray();
        var trial = new PairedTrial(first, probes[0].Route,
            new(attempt.HttpStatus, Acknowledgement(attempt.Response)!, false),
            FirstBaseline: Math.Max(0, attempt.BeforeQuantity!.Value), SecondBaseline: probes[0].Baseline,
            Additional: probes.Skip(1).ToArray());
        // A restart after reservation must not schedule a second copy of this POST.
        await using (var tx = await db.Database.BeginTransactionAsync(token))
        {
            if (recorded)
            {
                // Do not release already recorded backlog pieces with the verified route.
                var barcodes = history.Select(x => x.SerialNumber!.Trim().ToUpperInvariant()).Distinct().ToArray();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE mes_delivery d SET state=mes_delivery_state_code('NEEDS_REVIEW'),next_retry_at=NULL,
                        detail='Barcode already recorded in MES. Verify history before release.',updated_at=now()
                    FROM production_result_events e WHERE e."Id"=d.result_id AND d.wo={plan.Wo}
                      AND d.process={ProductionProcessValueConverter.ToCode(plan.Process)}
                      AND e."PartNo"={plan.Part} AND e."LineName"={plan.Line} AND d.destination IS NULL
                      AND d.state IN (mes_delivery_state_code('WAITING_PROFILE'),mes_delivery_state_code('QUEUED'))
                      AND upper(trim(e."SerialNumber"))=ANY({barcodes})
                      AND NOT EXISTS(SELECT FROM mes_wo_attempt a WHERE a.result_id=d.result_id)
                    """,token);
            }
            var reserved = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_wo_attempt SET state=mes_attempt_state_code('RESERVED'),verification_checks=0,
                    response={trial.Encode()},updated_at=now()
                WHERE id={attempt.Id} AND state=mes_attempt_state_code({attempt.State}) AND route_id={first.Id}
                    AND NOT EXISTS (SELECT FROM mes_failure_visibility WHERE result_id={id} AND restored_at IS NULL)
                """, token);
            if (reserved != 1) throw new ModelProfileException("Trial already resolved or hidden.", 409);
            await RecordAsync(id, "SENDING", "Testing remaining groups for the original serial.",
                System.Text.Json.JsonSerializer.Serialize(trial.Probes().Select(p => Station(plan, p.Route))));
            await tx.CommitAsync(token);
        }
        return await SendSecondAsync(result, plan, attempt.Id, trial, token);
    }
}
