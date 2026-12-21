using RotorMonitor.Api.Production.Services;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

// Called while holding the session advisory lock for this WO/process. No database
// transaction is kept open during MES calls. Intent is durable before sending.
public sealed partial class WorkOrderDeliveryPlanService(RotorMonitorDbContext db, ModelProfileService profiles)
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
        long attemptId, string state, ModelProfileService.DeliveryResponse reply, bool advance = false)
    {
        await using var tx = await db.Database.BeginTransactionAsync(CancellationToken.None);
        await AttemptStateAsync(attemptId, "REJECTED", reply.Status, reply.Body);
        await new RotorQuotaService(db).FinishAsync(plan.Wo, result.SerialNumber, "full");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_wo_route SET stop_reason={state}, stopped_at=now(),stop_response={reply.Body}
            WHERE id={route.Id} AND stop_reason IS NULL
            """,CancellationToken.None);
        var destination = Destination(plan,route);
        await RecordAsync(result.Id, advance ? "SENDING" : state, reply.Body, destination);
        await tx.CommitAsync(CancellationToken.None);
        return new(state,reply.Body,destination) { Persisted=true };
    }

    private async Task<Outcome> ParkLockedAsync(long id, long attemptId, ModelProfileService.DeliveryResponse reply, string wo, string serial)
    {
        await using var tx = await db.Database.BeginTransactionAsync(CancellationToken.None);
        await AttemptStateAsync(attemptId, "REJECTED", reply.Status, reply.Body, invalidateRoute: true);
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
        var side = result.ProcessType == ProductionProcesses.ActiveBalance
            ? RotorPartRules.Classify(result.PartName) : RotorPartKind.Single;
        var twin = side is RotorPartKind.Front or RotorPartKind.Rear;
        var unresolved = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT 1 FROM mes_wo_attempt a JOIN mes_wo_route r ON r.id=a.route_id
                JOIN mes_wo_plan p ON p.id=r.plan_id WHERE p.work_order_id={wo.Id} AND p.process={ProductionProcessValueConverter.ToCode(result.ProcessType)}
                AND ({twin} OR (p.part={result.PartNo} AND p.line={result.LineName})) AND a.result_id<>{id}
                AND a.state IN (mes_attempt_state_code('RESERVED'),mes_attempt_state_code('VERIFYING'),mes_attempt_state_code('UNKNOWN'))
                AND NOT EXISTS (SELECT FROM mes_delivery parent JOIN mes_delivery child ON
                        parent.destination->>'ReviewProbeId'=child.result_id::text AND child.wo=parent.wo AND child.process=parent.process
                    WHERE parent.result_id=a.result_id AND a.state=mes_attempt_state_code('UNKNOWN')
                      AND (child.result_id={id} OR child.state=mes_delivery_state_code('SENT')))) AS "Value"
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
            if (pending.State == "VERIFYING" && pending.Response?.StartsWith(TwinPrefix, StringComparison.Ordinal) == true)
                return await VerifyPairAsync(result, plan, pending.Id, DecodeTwin(pending.Response), token);
            if (pending.State == "ACCEPTED")
            {
                if ((!previousRoute.Verified || previousRoute.Rejected) &&
                    !(await ReadYieldAsync(result, token)).ContainsKey(previousRoute.Group))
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
        if (plan.Process == ProductionProcesses.ActiveBalance)
            activeGroups.RemoveWhere(group => !RotorPartRules.AllowsGroup(side, group));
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
        // Discovery is WO-specific. A previous model profile cannot exclude a
        // station returned by this line, or outrank a group already in yield.
        Dictionary<string, int?>? discovery = null;
        MesTrialStation? profileStation = null;
        if (recovery == null && !routes.Any(x => x.Verified && !x.Rejected))
        {
            discovery = await ReadYieldAsync(result, token);
            if (requestedStations == null && !unlockProbe && routes.Length == 0)
                profileStation = await TryProfileStationAsync(result, plan, discovery, activeGroups, twin, token);
            var current = profileStation != null ? new[] { profileStation } :
                await RefreshRoutesAsync(id, result, plan, discovery.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), token);
            routes = (await EligibleRoutesAsync()).Where(x => current.Contains(Station(plan, x)))
                .OrderByDescending(x => discovery.ContainsKey(x.Group)).ToArray();
            await TraceAsync(result, plan, null, "ROUTE_LOOKUP", routes.Length == 0 ? TraceStatus.Failed : TraceStatus.Confirmed,
                new { source = profileStation != null ? "PROFILE" : "LINE_INFO",
                    reason = routes.Length == 0 ? "NO_ELIGIBLE_STATION" : "CANDIDATES_FOUND",
                    metric = result.Result, groups = routes.Select(r => new { group = r.Group, quantity = discovery.GetValueOrDefault(r.Group) }) });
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
        // The profile supplies one destination, not the number of stages on the line.
        if (requestedStations == null && recovery == null && !twin && routes.Length == 1 &&
            plan.PartTarget > plan.WoTarget && total == plan.WoTarget && stopped.Count == 0 &&
            await WasProfileRouteAsync(routes[0].Id, token))
        {
            await RefreshRoutesAsync(id, result, plan, await HistoryAsync(result, token), token);
            routes = await EligibleRoutesAsync();
        }
        // Only a single planned group may consume the whole part quota. Filtering
        // a multi-group plan for a manual retry must not increase its allowance.
        var singleGroup = plan.PartTarget > plan.WoTarget && recovery == null && routes.Length == 1;
        var deliveryLimit = (long)plan.PartTarget + (singleGroup ? 0 : extra);
        if (total >= deliveryLimit && stopped.Count == 0)
            return new("NEEDS_REVIEW", "The part delivery quota has been reached. No additional piece was sent.");
        var multi = !twin && (plan.PartTarget > plan.WoTarget || routes.Count(r => RotorSequence(r.Group) != int.MaxValue) > 1);
        if (multi && requestedStations == null)
            routes = routes.OrderByDescending(r => r.Verified || discovery?.ContainsKey(r.Group) == true)
                .ThenBy(r => RotorSequence(r.Group)).ToArray();
        var confirmed = routes.FirstOrDefault(x => x.Verified && !x.Rejected);
        var candidates = (!multi && confirmed != null ? new[] { confirmed } : routes.Where(x => !x.Rejected).ToArray()).ToList();
        if (requestedStations != null) candidates.RemoveAll(x => !requestedStations.Contains(Station(plan, x)));
        if (twin && requestedStations == null && discovery != null)
        {
            candidates.RemoveAll(c => stopped.ContainsKey(c.Group));
            if (candidates.Count == 0 && routes.FirstOrDefault(r => stopped.ContainsKey(r.Group)) is { } endedTwin)
                return new(stopped[endedTwin.Group].Reason, stopped[endedTwin.Group].Response, Destination(plan, endedTwin));
            var matching = candidates.Where(c => discovery.ContainsKey(c.Group)).ToList();
            if (matching.Count > 1 || (discovery.Keys.Any(g => !RotorPartRules.IsSplit(g)) && discovery.Keys.Any(RotorPartRules.IsSplit)))
            {
                await TraceAsync(result, plan, null, "REVIEW_REQUIRED", TraceStatus.Failed, new { reason = "CONFLICTING_TWIN_GROUPS" });
                return new("NEEDS_REVIEW", "Conflicting twin groups in MES yield. No piece sent.");
            }
            if (matching.Count == 1) candidates = matching;
            else if (discovery.Keys.Any(RotorPartRules.IsSplit))
                candidates.RemoveAll(c => !RotorPartRules.IsSplit(c.Group));
            else if (discovery.Count == 0 && candidates.Count > 1)
            {
                var ordered = candidates.OrderBy(c => RotorPartRules.IsSplit(c.Group)).ToArray();
                if (!unlockProbe && total < deliveryLimit)
                    return await StartTwinAsync(result, plan, ordered, token);
                candidates = [ordered[0]];
            }
        }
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

            // Verification belongs to the WO/part/process/line route, not to each serial.
            int? beforeQuantity = null;
            if (!route.Verified)
            {
                var baseline = discovery ?? await ReadYieldAsync(result, token);
                discovery = null;
                if (!baseline.ContainsKey(route.Group) && !multi && baseline.Keys.Any(activeGroups.Contains) &&
                    !(profileStation != null && candidates[index] != candidates[0] && baseline.Keys.All(g => g == profileStation.Group)))
                {
                    if (requestedStations == null)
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
                    await TraceAsync(result, plan, route, "REVIEW_REQUIRED", TraceStatus.Failed, new { reason = "GROUP_ABSENT_FROM_YIELD" });
                    return new("NEEDS_REVIEW", $"Group {route.Group} is absent from /mes/get-mo-pass-yield. No piece sent.", Destination(plan, route));
                }
                beforeQuantity = baseline.TryGetValue(route.Group, out var count) ? count : -1;
                if (beforeQuantity == null)
                    return new("WAITING_PROFILE", $"Waiting for the MES result quantity for {route.Group} before sending.");
            }
            if (twin && !RotorPartRules.IsSplit(route.Group))
                await EnsureSharedQuotaAsync(plan, result, token);

            var attemptId = recovery != null
                ? await RouteRecoveryService.ReserveAsync(db, id, recovery, route.Id, beforeQuantity, token)
                : (await db.Database.SqlQuery<long>($"""
                INSERT INTO mes_wo_attempt(result_id,route_id,state,before_quantity) VALUES({id},{route.Id},mes_attempt_state_code('RESERVED'),{beforeQuantity}) RETURNING id AS "Value"
                """).ToListAsync(token)).Single();
            await RecordAsync(id, "SENDING", "Sending one piece using this WO's reserved group quota.", Destination(plan, route));
            ModelProfileService.DeliveryResponse reply;
            try
            {
                reply = await profiles.SendTrialAsync(id, Station(plan, route), attemptId, route.Id, token);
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
            if (!route.Verified)
                await TraceReplyAsync(result, plan, route, reply, beforeQuantity,
                    recovery != null || requestedStations != null ? "MANUAL" :
                    profileStation == Station(plan, route) ? "PROFILE" : "DISCOVERY");
            if (state == "WAITING_MES_UNLOCK")
            {
                return await ParkLockedAsync(id, attemptId, reply, plan.Wo, result.SerialNumber);
            }
            if (state is "MES_FULL" or "MES_CLOSED")
            {
                if (state == "MES_FULL" && requestedStations == null && !unlockProbe && !twin && candidates.Count == 1 &&
                    RotorSequence(route.Group) != int.MaxValue &&
                    (profileStation != null || await WasProfileRouteAsync(route.Id, token)))
                {
                    // A profile hit skipped line info. Persist Full before looking for the next stage.
                    var stoppedResult = await StopGroupAsync(result, plan, route, attemptId, state, reply);
                    var available = await RefreshRoutesAsync(id, result, plan, await HistoryAsync(result, token), token);
                    candidates.AddRange((await EligibleRoutesAsync()).Where(r => !r.Rejected && available.Contains(Station(plan, r)) &&
                        RotorSequence(r.Group) > RotorSequence(route.Group) && RotorSequence(r.Group) != int.MaxValue &&
                        !stopped.ContainsKey(r.Group)).OrderBy(r => RotorSequence(r.Group)));
                    if (candidates.Count == 1) return stoppedResult;
                    stopped[route.Group] = new(route.Group, state, reply.Body);
                    multi = true;
                    singleGroup = false;
                    deliveryLimit = (long)plan.PartTarget + extra;
                    continue;
                }
                var advance = state == "MES_FULL" && multi && requestedStations == null && !unlockProbe &&
                    candidates.Skip(index + 1).Any(c => !stopped.ContainsKey(c.Group));
                var full = await StopGroupAsync(result, plan, route, attemptId, state, reply, advance);
                if (!advance) return full;
                stopped[route.Group] = new(route.Group, state, reply.Body);
                continue;
            }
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
            var evidence = attemptState == "VERIFYING" && profileStation == Station(plan, route)
                ? ProfilePrefix + reply.Body : reply.Body;
            await AttemptStateAsync(attemptId, attemptState, reply.Status, evidence,
                invalidateRoute: route.Verified && state != "SENT");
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
                    var current = await RefreshRoutesAsync(id, result, plan, await HistoryAsync(result, token), token,
                        rejectedProfileRoute: profileStation == Station(plan, route) ? route.Id : null);
                    candidates.AddRange((await EligibleRoutesAsync()).Where(x => !x.Rejected && current.Contains(Station(plan, x)) &&
                        candidates.All(c => Station(plan, c) != Station(plan, x))));
                }
                continue;
            }
            if (route.Verified)
            {
                await new RotorQuotaService(db).FinishAsync(plan.Wo, result.SerialNumber, "accepted");
                return new("SENT", $"HTTP {reply.Status}: {reply.Body}", Destination(plan, route));
            }
            return await VerifyAsync(id, result, plan, route,
                new(attemptId, route.Id, "VERIFYING", reply.Status, evidence, beforeQuantity), token);
        }
        var ended = candidates.FirstOrDefault(c => stopped.ContainsKey(c.Group));
        if (ended != null)
        {
            var stop = stopped[ended.Group];
            return new(stop.Reason, stop.Response, Destination(plan, ended));
        }
        return await NoDestinationAsync(plan, "No confirmed destination with remaining quota. Review line groups and retry; no successful quantity was counted.", token);
    }

    // Retain catalog order for unnamed stages, order ROTOR1...ROTOR10 numerically.
    private static int RotorSequence(string group) => RotorPartRules.Stage(group);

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

    private async Task<HashSet<string>> HistoryAsync(ProductionResultEvent result, CancellationToken token) =>
        (await ReadYieldAsync(result, token)).Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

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

    internal Task<Plan?> FindPlanAsync(string wo, string process, string part, string line, CancellationToken token) =>
        db.Database.SqlQuery<Plan>($"""
            SELECT id AS "Id",{wo}::text AS "Wo",{process}::text AS "Process",part AS "Part",line AS "Line",part_target AS "PartTarget",wo_target AS "WoTarget"
            FROM mes_wo_plan WHERE work_order_id=(SELECT "Id" FROM work_orders WHERE "WorkOrderNumber"={wo}) AND process={ProductionProcessValueConverter.ToCode(process)} AND part={part} AND line={line}
            """).SingleOrDefaultAsync(token);

    internal Task<Route[]> RoutesAsync(long plan, CancellationToken token) => db.Database.SqlQuery<Route>($"""
        SELECT id AS "Id",group_name AS "Group",section AS "Section",station AS "Station",ordinal AS "Ordinal",verified AS "Verified",rejected AS "Rejected"
        FROM mes_wo_route WHERE plan_id={plan} ORDER BY ordinal,id
        """).ToArrayAsync(token);

    private Task<long> UsedAsync(Plan plan, string? group, CancellationToken token) =>
        db.Database.SqlQuery<long>($"""
            SELECT qty AS "Value" FROM mes_usage_count
            WHERE wo={plan.Wo} AND process={ProductionProcessValueConverter.ToCode(plan.Process)}
              AND part={plan.Part} AND group_name={group ?? ""}
            """).SingleOrDefaultAsync(token);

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

    // Persist failures and revoke trust together so a restart cannot reuse a failed route.
    private Task<int> AttemptStateAsync(long id, string state, int? status, string? response, bool invalidateRoute = false) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
        WITH changed AS (
            UPDATE mes_wo_attempt SET state=mes_attempt_state_code({state}),http_status={status},response={response},updated_at=now()
            WHERE id={id} RETURNING route_id
        )
        UPDATE mes_wo_route r SET verified=false FROM changed c WHERE {invalidateRoute} AND r.id=c.route_id AND r.verified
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
