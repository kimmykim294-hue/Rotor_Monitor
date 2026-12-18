using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Services;

// Called while holding the session advisory lock for this WO/process. No database
// transaction is kept open during MES calls. Intent is durable before sending.
public sealed class WorkOrderDeliveryPlanService(RotorMonitorDbContext db, ModelProfileService profiles)
{
    private const int MaxYieldChecks = 3;
    private const string MoUnavailable = "FAIL:MO IS NOT INLINE OR CLOSED";
    private const string MoUnavailableDetail = "MES rejected the work order: MO is not inline or is closed. Check the work order status in MES.";

    public sealed record Plan(long Id, string Wo, string Process, string Part, string Line, int PartTarget, int WoTarget);
    public sealed record Route(long Id, string Group, string Section, string Station, int Ordinal, bool Verified, bool Rejected);
    private sealed record StoppedGroup(string Name,string Reason,string Response);
    private sealed record Attempt(long Id, long RouteId, string State, int? HttpStatus, string? Response, int? BeforeQuantity);
    public sealed record Outcome(string State, string Detail, string? Destination = null)
    {
        internal bool Persisted { get; init; }
    }

    internal static async Task EnsureManualSendAllowedAsync(RotorMonitorDbContext db, long id, CancellationToken token)
    {
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM mes_delivery d JOIN mes_delivery_locks l USING (wo,process)
                WHERE d.result_id={id}) AS "Value"
            """).SingleAsync(token))
            throw new ModelProfileException("Waiting for MES unlock. The worker will retry automatically.", 409);
    }

    // The normal WO/process advisory lock is held throughout. Never reject the route
    // or rotate groups for a temporary lock. Keep the attempt as a definite non-send.
    private async Task<Outcome> StopGroupAsync(ProductionResultEvent result, Plan plan, Route route,
        long attemptId, string state, ModelProfileService.DeliveryResponse reply)
    {
        await using var tx = await db.Database.BeginTransactionAsync(CancellationToken.None);
        await AttemptStateAsync(attemptId, "REJECTED", reply.Status, reply.Body);
        await new RotorQuotaService(db).FinishAsync(plan.Wo, result.SerialNumber, "full");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_wo_route SET stop_reason={state}, stopped_at=now(),stop_response={reply.Body}
            WHERE id={route.Id} AND stop_reason IS NULL
            """,CancellationToken.None);
        var destination = Destination(plan,route);
        await RecordAsync(result.Id,state,reply.Body,destination);
        await tx.CommitAsync(CancellationToken.None);
        return new(state,reply.Body,destination) { Persisted=true };
    }

    private async Task<Outcome> ParkLockedAsync(long id, long attemptId, ModelProfileService.DeliveryResponse reply, string wo, string serial)
    {
        await using var tx = await db.Database.BeginTransactionAsync(CancellationToken.None);
        await AttemptStateAsync(attemptId, "REJECTED", reply.Status, reply.Body);
        await new RotorQuotaService(db).FinishAsync(wo, serial, "full");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO mes_delivery_locks AS l
                (wo,process,locked_at,last_attempt_at,next_retry_at,retry_count,last_response,probe_result_id)
            SELECT wo,process,now(),now(),mes_next_hour(now()),1,{reply.Body},result_id
            FROM mes_delivery WHERE result_id={id}
            ON CONFLICT (wo,process) DO UPDATE SET last_attempt_at=now(),next_retry_at=mes_next_hour(now()),
                retry_count=l.retry_count+1,last_response=EXCLUDED.last_response,probe_result_id=EXCLUDED.probe_result_id
            """, CancellationToken.None);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery SET state=mes_delivery_state_code('QUEUED'),detail={reply.Body},
                next_retry_at=NULL,updated_at=now() WHERE result_id={id}
            """, CancellationToken.None);
        await tx.CommitAsync(CancellationToken.None);
        return new("WAITING_MES_UNLOCK", reply.Body) { Persisted = true };
    }

    public async Task<Outcome> ProcessAsync(long id, bool prepareOnly, CancellationToken token, MesTrialStation[]? requestedStations = null,
        RouteRecoveryService.Trial? recovery = null, bool unlockProbe = false)
    {
        var result = await db.ProductionResultEvents.AsNoTracking().Include(x => x.WorkOrderRecord)
            .SingleAsync(x => x.Id == id, token);
        result.PartName = await RotorPartLookup.EffectiveAsync(db, result, token);
        var wo = result.WorkOrderRecord!;
        if (result.Result == "NG" || result.Disposition != "PRODUCTION")
            return new("EXCLUDED_NG", "This result is excluded from MES delivery.");
        if (string.IsNullOrWhiteSpace(result.PartNo) || string.IsNullOrWhiteSpace(result.LineName))
            return new("NEEDS_REVIEW", "Part number and production line are required.");
        if (requestedStations != null)
        {
            var allowed = (await profiles.TrialStationsAsync(id, token, configuring: true)).DistinctBy(x => x.Group).ToArray();
            if (requestedStations.Length == 0 || requestedStations.Except(allowed).Any())
                throw new ModelProfileException("Select only the first station of each group from the current line info.", 400);
        }
        var duplicate = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT 1 FROM mes_delivery_read WHERE wo={wo.WorkOrderNumber}
                AND process={result.ProcessType} AND part={result.PartNo} AND barcode={result.SerialNumber}
                AND result_id<>{id} AND state IN ('SENT','SENT_PENDING_PROFILE','VERIFYING_GROUP','UNVERIFIED','SENDING')) AS "Value"
            """).SingleAsync(token);
        if (duplicate) return new("NEEDS_REVIEW", "Another result for this barcode is sent or unresolved. No duplicate was sent.");
        var unresolved = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT 1 FROM mes_wo_attempt a JOIN mes_wo_route r ON r.id=a.route_id
                JOIN mes_wo_plan p ON p.id=r.plan_id WHERE p.work_order_id={wo.Id} AND p.process={ProductionProcessValueConverter.ToCode(result.ProcessType)}
                AND p.part={result.PartNo} AND p.line={result.LineName} AND a.result_id<>{id}
                AND a.state IN (mes_attempt_state_code('RESERVED'),mes_attempt_state_code('VERIFYING'),mes_attempt_state_code('UNKNOWN'))) AS "Value"
            """).SingleAsync(token);
        if (unresolved) return new("WAITING_PROFILE", "Another piece is awaiting MES verification for this WO/part. Resolve that attempt before sending more pieces.");

        var plan = await FindPlanAsync(wo.WorkOrderNumber, result.ProcessType, result.PartNo, result.LineName, token);
        if (plan == null)
        {
            if (wo.TargetQty <= 0) return new("WAITING_PROFILE", "The work order target is not available.");
            int partTarget;
            try
            {
                var targets = JsonSerializer.SerializeToElement(await profiles.PartTargetsAsync(wo.WorkOrderNumber, [result.PartNo], token));
                if (!targets.TryGetProperty(result.PartNo, out var value) || !value.TryGetInt32(out partTarget) || partTarget <= 0)
                    return new("WAITING_PROFILE", "A positive requiredQty for this part and WO is required.");
            }
            catch (ModelProfileException ex) when (ex.RecommendationTargetUnavailable)
            {
                // The WO detail lookup also verifies and stores the plan quantity for this exact part.
                var part = PartTargetProgress.Normalize(result.PartNo);
                partTarget = await db.Database.SqlQuery<int>($"""
                    SELECT plan_qty AS "Value" FROM work_order_part_targets
                    WHERE work_order_id={wo.Id} AND part_no={part}
                      AND lookup_status={(short)PartTargetLookupStatus.Ready} AND plan_qty>0
                    """).SingleOrDefaultAsync(token);
                if (partTarget <= 0) return new("WAITING_PROFILE", ex.Message);
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO mes_wo_plan(work_order_id,process,part,line,part_target,wo_target)
                VALUES({wo.Id},{ProductionProcessValueConverter.ToCode(result.ProcessType)},{result.PartNo},{result.LineName},{partTarget},{wo.TargetQty})
                ON CONFLICT DO NOTHING
                """, token);
            plan = (await FindPlanAsync(wo.WorkOrderNumber, result.ProcessType, result.PartNo, result.LineName, token))!;
        }

        var pending = await db.Database.SqlQuery<Attempt>($"""
            SELECT id AS "Id", route_id AS "RouteId",mes_attempt_state_name(state) AS "State",http_status AS "HttpStatus",response AS "Response", before_quantity AS "BeforeQuantity"
            FROM mes_wo_attempt WHERE result_id={id} AND state<>mes_attempt_state_code('REJECTED')
            """).SingleOrDefaultAsync(token);
        if (pending != null)
        {
            var previousRoute = (await RoutesAsync(plan.Id, token)).Single(x => x.Id == pending.RouteId);
            if (pending.State == "ACCEPTED")
            {
                if (!(await ReadYieldAsync(result, token)).ContainsKey(previousRoute.Group))
                    return new("UNVERIFIED", $"Previously accepted group {previousRoute.Group} is missing from MES yield. No resend.", Destination(plan, previousRoute));
                await new RotorQuotaService(db).FinishAsync(plan.Wo, result.SerialNumber, "accepted");
                await SaveProfileAsync(result, plan, previousRoute, token);
                return new("SENT", "MES delivery and destination are confirmed.", Destination(plan, previousRoute));
            }
            if (pending.State is "RESERVED" or "UNKNOWN")
                return new("UNVERIFIED", "An interrupted or timed-out send may have reached MES. Verify the barcode before retrying.", Destination(plan, previousRoute));
            if (pending.BeforeQuantity == null)
                return new("UNVERIFIED", "The original MES count is unavailable. Verify the barcode before retrying.", Destination(plan, previousRoute));
            return await VerifyAsync(id, result, plan, previousRoute, pending, token);
        }
        if (await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM mes_wo_attempt WHERE result_id={id} AND state=mes_attempt_state_code('REJECTED')) AS \"Value\"").SingleAsync(token))
            await new RotorQuotaService(db).FinishAsync(wo.WorkOrderNumber, result.SerialNumber, "full");

        // Older workers could reject an acknowledged send after a single empty history read.
        var priorReplies = await db.Database.SqlQuery<string>($"""
            SELECT response AS "Value" FROM mes_wo_attempt
            WHERE result_id={id} AND http_status=200 AND response IS NOT NULL
              AND state=mes_attempt_state_code('REJECTED')
            """).ToListAsync(token);
        if (priorReplies.Any(body => ModelProfileService.DeliveryState(new(200, body, false)) == "SENT"))
            return new("UNVERIFIED", "MES previously acknowledged this barcode. Verify its history before any further send.");

        var activeGroups = await profiles.ActiveGroupsAsync(plan.Process, token);
        if (result.ProcessType == ProductionProcesses.ActiveBalance)
        {
            var side = RotorPartRules.Classify(result.PartName);
            if (side == RotorPartKind.Front) activeGroups.Remove("ROTOR_BALANCE_R");
            if (side == RotorPartKind.Rear) activeGroups.Remove("ROTOR_BALANCE_F");
        }
        async Task<Route[]> EligibleRoutesAsync() =>
            (await RoutesAsync(plan.Id, token)).Where(route => activeGroups.Contains(route.Group)).ToArray();

        var routes = await EligibleRoutesAsync();
        if (recovery != null)
        {
            var selected = recovery.Input.Station;
            if (!activeGroups.Contains(selected.Group) || selected.Line != plan.Line)
                throw new ModelProfileException("The selected destination is not available for this part.", 409);
            // New candidates stay disabled for automatic delivery until yield verification.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO mes_wo_route(plan_id,group_name,section,station,ordinal,rejected)
                SELECT {plan.Id},{selected.Group},{selected.Section},{selected.Station},COALESCE(max(ordinal),0)+1,true
                FROM mes_wo_route WHERE plan_id={plan.Id} ON CONFLICT DO NOTHING
                """, token);
            var selectedRoute = (await EligibleRoutesAsync()).SingleOrDefault(x => x.Group == selected.Group);
            if (selectedRoute == null || Station(plan, selectedRoute) != selected)
                throw new ModelProfileException("The saved station differs from MES line info. Review the WO plan first.", 409);
            routes = [selectedRoute with { Verified = false, Rejected = false }];
        }
        else if (requestedStations != null)
        {
            foreach (var route in routes.Where(x => x.Rejected && requestedStations.Contains(Station(plan, x))))
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE mes_wo_route SET rejected=false WHERE id={route.Id}", token);
            routes = await EligibleRoutesAsync();
        }
        // A profile can contain only the first station of a multi-group line.
        // Resolve the line once for a larger part plan, then reuse the saved WO routes.
        if (plan.PartTarget <= plan.WoTarget && (routes.Length == 0 || routes.All(x => x.Rejected)))
        {
            await SeedProfileRoutesAsync(result, plan, activeGroups, token);
            routes = await EligibleRoutesAsync();
        }
        // Re-read line info only when discovering or recovering from rejected routes.
        // A verified route stays frozen for this WO; changes to the model cannot reroute it.
        HashSet<string>? history = null;
        if (routes.Length == 0 || routes.All(x => x.Rejected))
        {
            history = await HistoryAsync(result, token);
            await RefreshRoutesAsync(id, result, plan, history, token);
            routes = await EligibleRoutesAsync();
        }
        // The original plan determines routing. Extensions only change capacity.
        var extra = await db.Database.SqlQuery<int>($"""
            SELECT additional_qty AS "Value" FROM work_order_part_progress WHERE work_order_id={wo.Id}
                AND process={ProductionProcessValueConverter.ToCode(plan.Process)} AND part_no={PartTargetProgress.Normalize(plan.Part)}
            """).SingleOrDefaultAsync(token);
        var stopped = await db.Database.SqlQuery<StoppedGroup>($"""
            SELECT DISTINCT ON (r.group_name) r.group_name AS "Name",r.stop_reason AS "Reason",r.stop_response AS "Response"
            FROM mes_wo_route r JOIN mes_wo_plan p ON p.id=r.plan_id
            WHERE p.work_order_id={wo.Id} AND p.process={ProductionProcessValueConverter.ToCode(plan.Process)}
                AND upper(trim(p.part))={PartTargetProgress.Normalize(plan.Part)} AND r.stop_reason IS NOT NULL
            ORDER BY r.group_name,r.stopped_at
            """).ToDictionaryAsync(x=>x.Name,StringComparer.OrdinalIgnoreCase,token);
        var total = await UsedAsync(plan, null, token);
        // Only a single planned group may consume the whole part quota. Filtering
        // a multi-group plan for a manual retry must not increase its allowance.
        var singleGroup = plan.PartTarget > plan.WoTarget && recovery == null && routes.Length == 1;
        var deliveryLimit = (long)plan.PartTarget + (singleGroup ? 0 : extra);
        if (total >= deliveryLimit && stopped.Count == 0)
            return new("NEEDS_REVIEW", "The part delivery quota has been reached. No additional piece was sent.");
        var multi = plan.PartTarget > plan.WoTarget;
        var confirmed = routes.FirstOrDefault(x => x.Verified && !x.Rejected);
        var candidates = (!multi && confirmed != null ? new[] { confirmed } : routes.Where(x => !x.Rejected).ToArray()).ToList();
        if (requestedStations != null) candidates.RemoveAll(x => !requestedStations.Contains(Station(plan, x)));
        if (candidates.Count == 0)
        {
            if (routes.Length == 0)
                return new("NEEDS_REVIEW", $"No active catalog group with a usable station on {plan.Line} for {plan.Process}, part {plan.Part}.");
            return await NoDestinationAsync(plan, "No eligible destination remains in the saved delivery plan.", token);
        }

        for (var index = 0; index < candidates.Count; index++)
        {
            var route = candidates[index];
            if (stopped.TryGetValue(route.Group, out var stop))
            {
                if (multi && requestedStations == null && candidates.Any(c => !c.Rejected && !stopped.ContainsKey(c.Group)))
                    continue;
                return new(stop.Reason, stop.Response, Destination(plan, route));
            }
            if (total >= deliveryLimit) continue;
            var limit = singleGroup ? deliveryLimit :
                (long)Math.Min(plan.PartTarget, plan.WoTarget) + (result.ExtensionNo != null || !multi ? extra : 0);
            if (await UsedAsync(plan, route.Group, token) >= limit) continue;
            // A model profile suggests a station. Only verification for this WO ends the trial.
            if (prepareOnly && route.Verified)
                return new("QUEUED", "Destination confirmed. Waiting for hourly delivery.", Destination(plan, route));

            var baseline = await ReadYieldAsync(result, token);
            if (!baseline.ContainsKey(route.Group) && (route.Verified ||
                (!multi && baseline.Keys.Any(activeGroups.Contains))))
            {
                // Never trust a stale verified route or seed a different single-group
                // profile when yield already identifies an eligible group for this side.
                if (!route.Verified && requestedStations == null)
                {
                    if (!candidates.Skip(index + 1).Any(c => baseline.ContainsKey(c.Group)))
                    {
                        // A profile copied from another WO can point to a split group
                        // while this line uses a shared group. Rediscover before sending.
                        await RefreshRoutesAsync(id, result, plan,
                            baseline.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), token);
                        candidates.AddRange((await EligibleRoutesAsync()).Where(c => !c.Rejected &&
                            baseline.ContainsKey(c.Group) && candidates.All(existing => existing.Id != c.Id)));
                    }
                    if (candidates.Skip(index + 1).Any(c => baseline.ContainsKey(c.Group))) continue;
                }
                return new("NEEDS_REVIEW", $"Group {route.Group} is absent from /mes/get-mo-pass-yield. No piece sent.", Destination(plan, route));
            }
            if (result.ProcessType == ProductionProcesses.ActiveBalance && route.Group is not ("ROTOR_BALANCE_F" or "ROTOR_BALANCE_R") &&
                RotorPartRules.Classify(result.PartName) is RotorPartKind.Front or RotorPartKind.Rear)
                await EnsureSharedQuotaAsync(plan, result, token);

            int? beforeQuantity = null;
            if (!route.Verified)
            {
                beforeQuantity = baseline.TryGetValue(route.Group, out var count) ? count : -1;
                if (beforeQuantity == null)
                    return new("WAITING_PROFILE", $"Waiting for the MES result quantity for {route.Group} before sending.");
            }
            var attemptId = recovery != null
                ? await RouteRecoveryService.ReserveAsync(db, id, recovery, route.Id, beforeQuantity, token)
                : (await db.Database.SqlQuery<long>($"""
                INSERT INTO mes_wo_attempt(result_id,route_id,state,before_quantity) VALUES({id},{route.Id},mes_attempt_state_code('RESERVED'),{beforeQuantity}) RETURNING id AS "Value"
                """).ToListAsync(token)).Single();
            await RecordAsync(id, "SENDING", "Sending one piece using this WO's reserved group quota.", Destination(plan, route));
            ModelProfileService.DeliveryResponse reply;
            try
            {
                reply = await profiles.SendTrialAsync(id, [Station(plan, route)], token, tryNextGroup: true, automaticPlan: true);
            }
            catch (ModelProfileException ex)
            {
                // Validation errors are raised before the outbound request.
                if (recovery != null)
                    return await RejectTrialAsync(id, attemptId, null, "Pre-send validation failed.",
                        new("NEEDS_REVIEW", "Route trial rejected: " + ex.Message));
                await AttemptStateAsync(attemptId, "REJECTED", null, "Pre-send validation failed.");
                throw;
            }
            var state = ModelProfileService.DeliveryState(reply);
            if (state == "WAITING_MES_UNLOCK")
            {
                return await ParkLockedAsync(id, attemptId, reply, plan.Wo, result.SerialNumber);
            }
            if (state is "MES_FULL" or "MES_CLOSED")
                return await StopGroupAsync(result, plan, route, attemptId, state, reply);
            var uncertain = state == "UNVERIFIED" && reply.Status is not (400 or 401 or 403 or 422 or 429);
            var attemptState = state == "SENT" ? (route.Verified ? "ACCEPTED" : "VERIFYING") :
                uncertain ? "UNKNOWN" : "REJECTED";
            if (recovery != null && attemptState == "REJECTED")
            {
                await new RotorQuotaService(db).FinishAsync(plan.Wo, result.SerialNumber, "full");
                var rejection = state == "WO_FULL" ? new Outcome(state, reply.Body)
                    : reply.Body.Contains(MoUnavailable, StringComparison.OrdinalIgnoreCase)
                        ? new Outcome("NEEDS_REVIEW", MoUnavailableDetail)
                        : new Outcome("NEEDS_REVIEW", $"Route trial rejected: HTTP {reply.Status} {reply.Body}");
                return await RejectTrialAsync(id, attemptId, reply.Status, reply.Body, rejection);
            }
            await AttemptStateAsync(attemptId, attemptState, reply.Status, reply.Body);
            if (state != "SENT")
            {
                await new RotorQuotaService(db).FinishAsync(plan.Wo, result.SerialNumber, uncertain ? "unknown" : "full");
                if (uncertain) return new("UNVERIFIED", reply.Body, Destination(plan, route));
                await RecordAsync(id, state == "WO_FULL" ? "WO_FULL" : "SEND_FAILED", $"HTTP {reply.Status}: {reply.Body}", Destination(plan, route));
                if (reply.Status is 401 or 403 or 429)
                    return new("WAITING_PROFILE", $"MES returned HTTP {reply.Status}. Waiting for access to the same destination.", Destination(plan, route));
                if (state == "WO_FULL" || route.Verified) return new(state == "WO_FULL" ? state : "NEEDS_REVIEW", reply.Body, Destination(plan, route));
                if (reply.Body.Contains(MoUnavailable, StringComparison.OrdinalIgnoreCase))
                    return new("NEEDS_REVIEW", MoUnavailableDetail, Destination(plan, route));
                await RejectRouteAsync(route.Id, token);
                await RecordAsync(id, "GROUP_NOT_FOUND", $"MES rejected {route.Group}. Checking other catalog destinations.", Destination(plan, route));
                // An unlock probe has a one-request budget even on a different routing error.
                if (unlockProbe)
                    return new("GROUP_NOT_FOUND", $"MES rejected {route.Group}. Waiting for next unlock probe.", Destination(plan, route));
                if (requestedStations == null && index == candidates.Count - 1)
                {
                    await RefreshRoutesAsync(id, result, plan, await HistoryAsync(result, token), token);
                    candidates.AddRange((await EligibleRoutesAsync()).Where(x => !x.Rejected && candidates.All(c => c.Id != x.Id)));
                }
                continue;
            }
            if (route.Verified)
            {
                await new RotorQuotaService(db).FinishAsync(plan.Wo, result.SerialNumber, "accepted");
                return new("SENT", $"HTTP {reply.Status}: {reply.Body}", Destination(plan, route));
            }
            return await VerifyAsync(id, result, plan, route,
                new(attemptId, route.Id, "VERIFYING", reply.Status, reply.Body, beforeQuantity), token);
        }
        var ended = candidates.FirstOrDefault(c => stopped.ContainsKey(c.Group));
        if (ended != null)
        {
            var stop = stopped[ended.Group];
            return new(stop.Reason, stop.Response, Destination(plan, ended));
        }
        return await NoDestinationAsync(plan, "No confirmed destination with remaining quota. Review line groups and retry; no successful quantity was counted.", token);
    }

    private async Task<Outcome> NoDestinationAsync(Plan plan, string detail, CancellationToken token)
    {
        var responsePattern = "%" + MoUnavailable + "%";
        var moUnavailable = await db.Database.SqlQuery<bool>($"""
            SELECT COALESCE(bool_and(r.rejected AND COALESCE(a.response LIKE {responsePattern},false)),false) AS "Value"
            FROM mes_wo_route r
            LEFT JOIN LATERAL (
                SELECT response FROM mes_wo_attempt WHERE route_id=r.id ORDER BY id DESC LIMIT 1
            ) a ON true
            WHERE r.plan_id={plan.Id}
            """).SingleAsync(token);
        return new("NEEDS_REVIEW", moUnavailable ? MoUnavailableDetail : detail);
    }

    private async Task SeedProfileRoutesAsync(ProductionResultEvent result, Plan plan, HashSet<string> activeGroups, CancellationToken token)
    {
        var profileCandidates = await db.ModelProfileRoutes.AsNoTracking()
            .Where(x => x.IsActive && x.ModelProfile!.Status == "CONFIRMED" &&
                x.ModelProfile.ModelName == result.WorkOrderRecord!.Model &&
                x.ModelProfile.ProcessType == plan.Process && x.StationName != null && x.SectionName != null &&
                (x.PartNoCondition == plan.Part || x.PartNoCondition == null) &&
                (x.LineName == plan.Line || x.LineName == null))
            .Select(x => new
            {
                Group = x.GroupNameFallback ?? x.MesGroup!.GroupName,
                Section = x.SectionName!, Station = x.StationName!, x.Id,
                Specificity = (x.PartNoCondition == plan.Part ? 2 : 0) + (x.LineName == plan.Line ? 1 : 0)
            }).ToArrayAsync(token);
        profileCandidates = profileCandidates.Where(x => activeGroups.Contains(x.Group) &&
            !string.IsNullOrWhiteSpace(x.Station) && !string.IsNullOrWhiteSpace(x.Section)).ToArray();
        var bestSpecificity = profileCandidates.Select(x => x.Specificity).DefaultIfEmpty(-1).Max();
        var preferred = profileCandidates.Where(x => x.Specificity == bestSpecificity)
            .OrderBy(x => x.Id).DistinctBy(x => new { x.Group, x.Section, x.Station }).Take(1).ToArray();
        var ordinal = (await RoutesAsync(plan.Id, token)).Select(x => x.Ordinal).DefaultIfEmpty(0).Max();
        foreach (var route in preferred)
        {
            ordinal++;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO mes_wo_route(plan_id,group_name,section,station,ordinal)
                VALUES({plan.Id},{route.Group},{route.Section},{route.Station},{ordinal}) ON CONFLICT DO NOTHING
                """, token);
        }
    }

    private async Task<Outcome> VerifyAsync(long id, ProductionResultEvent result, Plan plan, Route route, Attempt attempt, CancellationToken token)
    {
        await RecordAsync(id, "VERIFYING_GROUP", $"HTTP {attempt.HttpStatus}: {attempt.Response}. Checking the group quantity in /mes/get-mo-pass-yield.", Destination(plan, route));
        var recovery = await db.Database.SqlQuery<long?>($"""
            SELECT recovery_id AS "Value" FROM mes_wo_attempt WHERE id={attempt.Id}
            """).SingleAsync(token);
        Dictionary<string, int?> groups;
        try { groups = await ReadYieldAsync(result, token); }
        catch (Exception ex) when (ex is ModelProfileException or HttpRequestException or OperationCanceledException)
        {
            return new("VERIFYING_GROUP", $"MES yield verification is pending: {ex.Message} No resend has been made.", Destination(plan, route));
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

            await AttemptStateAsync(attempt.Id, "UNKNOWN", attempt.HttpStatus, attempt.Response);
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

    private async Task<HashSet<string>> HistoryAsync(ProductionResultEvent result, CancellationToken token) =>
        (await ReadYieldAsync(result, token)).Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

    private async Task<Dictionary<string, int?>> ReadYieldAsync(ProductionResultEvent result, CancellationToken token,
        bool includeBothResults = false)
    {
        var data = JsonSerializer.SerializeToElement(await profiles.DiscoverAsync(result.WorkOrderRecord!.WorkOrderNumber,
            result.ProcessType, token, allowEmpty: true));
        var model = data.GetProperty("modelName").GetString();
        if (!string.IsNullOrWhiteSpace(model) && !string.Equals(model, result.WorkOrderRecord.Model, StringComparison.OrdinalIgnoreCase))
            throw new ModelProfileException("MES history belongs to a different model.", 409);
        var totals = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        if (data.TryGetProperty("totals", out var values))
            foreach (var entry in values.EnumerateObject())
                totals[entry.Name] = includeBothResults
                    ? checked(entry.Value.GetProperty("pass").Deserialize<int?>() + entry.Value.GetProperty("fail").Deserialize<int?>())
                    : entry.Value.GetProperty(result.Result == "FAIL" ? "fail" : "pass").Deserialize<int?>();
        return data.GetProperty("routes").EnumerateArray().Select(x => x.GetProperty("groupName").GetString()!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(group => group, group => totals.GetValueOrDefault(group), StringComparer.OrdinalIgnoreCase);
    }

    private async Task RefreshRoutesAsync(long id, ProductionResultEvent result, Plan plan, HashSet<string> history, CancellationToken token)
    {
        var available = (await profiles.TrialStationsAsync(id, token, configuring: true))
            .DistinctBy(x => x.Group, StringComparer.OrdinalIgnoreCase).ToArray();
        var profile = await db.ModelProfiles.AsNoTracking().Include(x => x.Routes)
            .SingleOrDefaultAsync(x => x.ModelName == result.WorkOrderRecord!.Model && x.ProcessType == result.ProcessType, token);
        if (profile is { IsActive: false }) throw new ModelProfileException("The model profile is inactive.", 409);
        var preferred = profile?.Routes.Where(x => x.IsActive &&
            (x.PartNoCondition == result.PartNo || x.PartNoCondition == null) && (x.LineName == plan.Line || x.LineName == null))
            .OrderByDescending(x => x.PartNoCondition == result.PartNo && x.LineName == plan.Line)
            .ThenBy(x => x.Id).Select(x => x.GroupName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        var ordered = available.OrderBy(x => { var index = Array.FindIndex(preferred, name => string.Equals(name, x.Group, StringComparison.OrdinalIgnoreCase)); return index < 0 ? int.MaxValue : index; })
            .ThenByDescending(x => history.Contains(x.Group));
        var existing = await RoutesAsync(plan.Id, token);
        var ordinal = existing.Select(x => x.Ordinal).DefaultIfEmpty(0).Max();
        foreach (var station in ordered)
        {
            var saved = existing.SingleOrDefault(x => string.Equals(x.Group, station.Group, StringComparison.OrdinalIgnoreCase));
            if (saved != null)
            {
                // Reopen a stale route only when current line info, WO yield and an
                // already confirmed piece agree. Never retry the rejected piece here.
                if (saved.Rejected && history.Contains(station.Group) &&
                    saved.Station == station.Station && saved.Section == station.Section)
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE mes_wo_route SET rejected=false,verified=false WHERE id={saved.Id}
                          AND EXISTS (SELECT FROM mes_delivery_read d WHERE d.wo={plan.Wo}
                            AND d.part={plan.Part} AND d.process={plan.Process} AND d.state='SENT'
                            AND d.destination::jsonb->>'Line'={plan.Line}
                            AND d.destination::jsonb->>'Group'={station.Group}
                            AND d.destination::jsonb->>'Station'={station.Station})
                          AND NOT EXISTS (SELECT FROM mes_wo_attempt a WHERE a.route_id={saved.Id}
                            AND (a.result_id={id} OR a.response ILIKE '%MO IS NOT INLINE OR CLOSED%'))
                        """, token);
                if (!saved.Verified && (saved.Station != station.Station || saved.Section != station.Section))
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE mes_wo_route SET station={station.Station},section={station.Section},rejected=false WHERE id={saved.Id}
                          AND NOT EXISTS (SELECT 1 FROM mes_wo_attempt WHERE route_id={saved.Id})
                        """, token);
                continue;
            }
            ordinal++;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO mes_wo_route(plan_id,group_name,section,station,ordinal)
                VALUES({plan.Id},{station.Group},{station.Section},{station.Station},{ordinal}) ON CONFLICT DO NOTHING
                """, token);
        }
    }

    private async Task SaveProfileAsync(ProductionResultEvent result, Plan plan, Route route, CancellationToken token,
        long? recovery = null, string[]? recorded = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var model = result.WorkOrderRecord!.Model;
        var key = $"mes-profile:{model.ToUpperInvariant()}:{plan.Process}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))", token);
        var profile = await db.ModelProfiles.FromSqlInterpolated($"""
            SELECT * FROM model_profiles WHERE "ModelName"={model} AND "ProcessType"={ProductionProcessValueConverter.ToCode(plan.Process)} FOR UPDATE
            """).Include(x => x.Routes).SingleOrDefaultAsync(token);
        if (profile is { IsActive: false }) throw new ModelProfileException("Delivery is accepted, but the profile is inactive and was not changed.", 409);
        var before = JsonSerializer.Serialize(profile);
        if (profile == null)
        {
            profile = new() { ModelName = model, ProcessType = plan.Process, CreatedAt = DateTimeOffset.UtcNow };
            db.ModelProfiles.Add(profile);
        }
        var destinations = await RoutesAsync(plan.Id, token);
        foreach (var old in profile.Routes.Where(x => x.IsActive && x.PartNoCondition == plan.Part && x.LineName == plan.Line))
            if ((plan.PartTarget <= plan.WoTarget && old.GroupName != route.Group) ||
                destinations.Any(x => x.Group == old.GroupName && x.Rejected)) old.IsActive = false;
        var saved = profile.Routes.FirstOrDefault(x => x.PartNoCondition == plan.Part && x.LineName == plan.Line && x.GroupName == route.Group);
        if (saved == null) { saved = new(); profile.Routes.Add(saved); }
        saved.IsActive = true;
        saved.GroupName = route.Group; saved.StationName = route.Station; saved.SectionName = route.Section;
        saved.LineName = plan.Line; saved.PartNoCondition = plan.Part; saved.PartNameCondition = result.PartName;
        profile.Status = "CONFIRMED"; profile.SourceType = "MES_HISTORY"; profile.SourceWorkOrder = plan.Wo;
        profile.ConfirmedBy = "WO_GROUP_VERIFICATION";
        profile.ConfirmedAt = profile.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(token);
        if (recovery.HasValue)
            await RouteRecoveryService.PromoteAsync(db, recovery.Value, plan, route, recorded!, token);
        if (recovery.HasValue)
            await RecordAsync(result.Id, "SENT", $"MES yield confirmed {route.Group}. Model profile updated.", Destination(plan, route));
        var after = JsonSerializer.Serialize(profile);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO mes_profile_revision(profile_id,wo,work_order_id,before_json,after_json)
            VALUES({profile.Id},{plan.Wo},{result.WorkOrderRefId},{before}::jsonb,{after}::jsonb)
            """, token);
        await tx.CommitAsync(token);
    }

    private async Task EnsureSharedQuotaAsync(Plan plan, ProductionResultEvent result, CancellationToken token)
    {
        if (await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT 1 FROM rotor_quota WHERE wo={plan.Wo}) AS \"Value\"").SingleAsync(token)) return;
        var history = await profiles.ReadRotorHistoryAsync(plan.Wo, token);
        if (history.Blocker() is { } reason) throw new ModelProfileException(reason, 409);
        // The barcode query is time-bounded. WO yield may include older pieces.
        // Both sources describe overlapping production, so never add them together.
        var groups = await ReadYieldAsync(result, token, includeBothResults: true);
        var shared = groups.Where(x => x.Key.ToUpperInvariant() is not ("ROTOR_BALANCE_F" or "ROTOR_BALANCE_R")).ToArray();
        if (shared.Any(x => x.Value is null or < 0))
            throw new ModelProfileException("Shared Twin history contains an invalid MES group quantity. Check /mes/get-mo-pass-yield.", 409);
        var total = shared.Sum(x => x.Value!.Value);
        var estimated = history.unresolved.Count > 0 || total > history.front.Count + history.rear.Count;
        await new RotorQuotaService(db).InitializeAsync(new(plan.Wo, "", "", history.front.ToArray(), history.rear.ToArray()),
            plan.WoTarget, plan.WoTarget, plan.WoTarget,
            estimated ? "AUTO_ESTIMATED_MES_HISTORY" : "AUTO_VERIFIED_MES_HISTORY", token,
            history.unresolved.ToArray(), total);
    }

    private Task<Plan?> FindPlanAsync(string wo, string process, string part, string line, CancellationToken token) =>
        db.Database.SqlQuery<Plan>($"""
            SELECT id AS "Id",{wo}::text AS "Wo",{process}::text AS "Process",part AS "Part",line AS "Line",part_target AS "PartTarget",wo_target AS "WoTarget"
            FROM mes_wo_plan WHERE work_order_id=(SELECT "Id" FROM work_orders WHERE "WorkOrderNumber"={wo}) AND process={ProductionProcessValueConverter.ToCode(process)} AND part={part} AND line={line}
            """).SingleOrDefaultAsync(token);

    private Task<Route[]> RoutesAsync(long plan, CancellationToken token) => db.Database.SqlQuery<Route>($"""
        SELECT id AS "Id",group_name AS "Group",section AS "Section",station AS "Station",ordinal AS "Ordinal",verified AS "Verified",rejected AS "Rejected"
        FROM mes_wo_route WHERE plan_id={plan} ORDER BY ordinal,id
        """).ToArrayAsync(token);

    private Task<long> UsedAsync(Plan plan, string? group, CancellationToken token) => db.Database.SqlQuery<long>($"""
        SELECT count(*) AS "Value" FROM (
            SELECT d.result_id FROM mes_delivery_read d WHERE d.wo={plan.Wo} AND d.process={plan.Process} AND d.part={plan.Part}
              AND d.state='SENT' AND ({group}::text IS NULL OR d.destination::jsonb->>'Group'={group} OR
                EXISTS(SELECT 1 FROM jsonb_array_elements(CASE WHEN jsonb_typeof(d.destination::jsonb)='array'
                    THEN d.destination::jsonb ELSE '[]'::jsonb END) item WHERE item->>'Group'={group}))
            UNION
            SELECT a.result_id FROM mes_wo_attempt a JOIN mes_wo_route r ON r.id=a.route_id JOIN mes_wo_plan p ON p.id=r.plan_id
            WHERE p.work_order_id=(SELECT "Id" FROM work_orders WHERE "WorkOrderNumber"={plan.Wo}) AND p.process={ProductionProcessValueConverter.ToCode(plan.Process)} AND p.part={plan.Part}
              AND a.state<>mes_attempt_state_code('REJECTED') AND ({group}::text IS NULL OR r.group_name={group})
        ) pieces
        """).SingleAsync(token);

    private Task<int> RejectRouteAsync(long route, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"UPDATE mes_wo_route SET rejected=true WHERE id={route}", token);

    private async Task<Outcome> RejectTrialAsync(long id, long attemptId, int? status, string response, Outcome rejection)
    {
        await using var tx = await db.Database.BeginTransactionAsync(CancellationToken.None);
        await AttemptStateAsync(attemptId, "REJECTED", status, response);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery SET state=mes_delivery_state_code({rejection.State}),detail={rejection.Detail},
                updated_at=now(),next_retry_at=NULL WHERE result_id={id}
            """, CancellationToken.None);
        await tx.CommitAsync(CancellationToken.None);
        return rejection with { Persisted = true };
    }

    private Task<int> AttemptStateAsync(long id, string state, int? status, string? response) => db.Database.ExecuteSqlInterpolatedAsync($"""
        UPDATE mes_wo_attempt SET state=mes_attempt_state_code({state}),http_status={status},response={response},updated_at=now() WHERE id={id}
        """, CancellationToken.None);

    private Task<int> RecordAsync(long id, string state, string detail, string? destination) => db.Database.ExecuteSqlInterpolatedAsync($"""
        UPDATE mes_delivery SET state=mes_delivery_state_code({state}),detail={detail},destination={destination}::jsonb,updated_at=now() WHERE result_id={id}
        """, CancellationToken.None);

    private static MesTrialStation Station(Plan plan, Route route) => new(plan.Line, route.Section, route.Group, route.Station);
    private static string Destination(Plan plan, Route route) => JsonSerializer.Serialize(Station(plan, route));

    public static async Task<bool> QueueRetryAsync(RotorMonitorDbContext db, long id, CancellationToken token)
    {
        var result = await db.ProductionResultEvents.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { Wo = x.WorkOrderRecord!.WorkOrderNumber, x.WorkOrderRefId, x.ProcessType, x.PartNo, x.LineName }).SingleOrDefaultAsync(token);
        if (result == null) return false;
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var key = $"mes-delivery:{result.Wo}:{result.ProcessType}";
        if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended({key},0)) AS \"Value\"").SingleAsync(token)) return false;
        var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery SET state=mes_delivery_state_code('QUEUED'),detail='Retry queued. Destination and quota will be checked before sending.',updated_at=now(),next_retry_at=NULL
            WHERE result_id={id} AND state IN (mes_delivery_state_code('WAITING_PROFILE'),mes_delivery_state_code('WO_FULL'),mes_delivery_state_code('NEEDS_REVIEW')) AND result<>{ProductionResultValueConverter.ToCode("NG")}
            """, token);
        if (count != 1) return false;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_wo_route r SET rejected=false FROM mes_wo_plan p WHERE r.plan_id=p.id
              AND p.work_order_id={result.WorkOrderRefId} AND p.process={ProductionProcessValueConverter.ToCode(result.ProcessType)} AND p.part={result.PartNo} AND p.line={result.LineName} AND NOT r.verified
            """, token);
        await tx.CommitAsync(token);
        return true;
    }
}
