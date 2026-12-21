using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed class MesDeliveryRecheckService(RotorMonitorDbContext db, ModelProfileService profiles)
{
    private sealed record Failure(long Id, string Wo, string Process, string? Barcode, string State,
        string Result, DateTimeOffset Received, DateTimeOffset Updated, string? Detail)
    {
        public bool SharedTwin => Detail?.StartsWith("Shared Twin history contains", StringComparison.Ordinal) == true;
    }
    private sealed record Attempt(long Id, long RouteId, string GroupName, string Station, string Section,
        string Line, string State, int? Status, string? Response, int? BeforeQuantity);
    private sealed record KnownRoute(string Part, string Line, string GroupName, string Station);
    public sealed record Summary(int Total, int Confirmed, int Queued, int Held, int Skipped, string[] Errors, string[] Reasons)
    {
        internal RotorMonitor.Api.Contracts.MesTestDataRow[]? SerialHistory { get; init; }
    }

    public static async Task<bool> SetHiddenAsync(RotorMonitorDbContext db, long resultId, DateTimeOffset updatedAt,
        bool hidden, string actor, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var key = await db.Database.SqlQuery<string>($"""
            SELECT 'mes-delivery:' || wo || ':' || process AS "Value" FROM mes_delivery_read
            WHERE result_id={resultId} AND updated_at={updatedAt.ToUniversalTime()}
                AND state IN ('GROUP_NOT_FOUND','SEND_FAILED','NEEDS_REVIEW','UNVERIFIED')
            """).SingleOrDefaultAsync(token);
        if (key == null || !await db.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_xact_lock(hashtextextended({key},0)) AS "Value"
            """).SingleAsync(token)) return false;
        var current = await db.Database.SqlQueryRaw<long>("""
            SELECT result_id AS "Value" FROM mes_delivery WHERE result_id={0} AND updated_at={1}
                AND state IN (5,6,10,11) FOR UPDATE
            """, resultId, updatedAt.ToUniversalTime()).ToListAsync(token);
        if (current.Count == 0) return false;
        if (hidden)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO mes_failure_visibility(result_id,hidden_by) VALUES({resultId},{actor})
                ON CONFLICT DO NOTHING
                """, token);
        else
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_failure_visibility SET restored_at=now(),restored_by={actor}
                WHERE result_id={resultId} AND restored_at IS NULL
                """, token);
        await tx.CommitAsync(token);
        return true;
    }

    public static Task<string[]> PendingOrdersAsync(RotorMonitorDbContext db, CancellationToken token) =>
        db.Database.SqlQueryRaw<string>("""
            SELECT DISTINCT wo AS "Value" FROM mes_delivery d
            WHERE state IN (5,6,10,11) AND NOT EXISTS (
                SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL)
            ORDER BY wo
            """).ToArrayAsync(token);

    private const string ProtectedFailure = """
            (COALESCE(d.detail,'') LIKE 'Another result for this barcode is sent or unresolved%'
                OR COALESCE(d.detail,'') ILIKE '%MO IS NOT INLINE OR CLOSED%'
                OR COALESCE(d.detail,'') LIKE 'MES rejected the work order: MO is not inline or is closed%'
                OR EXISTS (SELECT FROM mes_wo_attempt a WHERE a.result_id=d.result_id
                    AND a.response ILIKE '%MO IS NOT INLINE OR CLOSED%'))
            """;

    // The previous worker marked even pre-send cancellations as UNVERIFIED.
    // Require positive evidence of a Twin preflight and no historical send intent.
    private Task<int> RecoverInterruptedTwinsAsync(string? workOrder, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery d SET state=mes_delivery_state_code('NEEDS_REVIEW'),
                detail='Shared Twin history contains unverified data. Interrupted before sending. Checking F/R history.',
                next_retry_at=now(),updated_at=now()
            WHERE d.state=mes_delivery_state_code('UNVERIFIED') AND d.destination IS NULL
              AND d.detail='Delivery was interrupted. Check the recorded attempt before retrying.'
              AND ({workOrder}::text IS NULL OR d.wo={workOrder})
              AND NOT EXISTS (SELECT FROM mes_failure_visibility v WHERE v.result_id=d.result_id AND v.restored_at IS NULL)
              AND NOT EXISTS (SELECT FROM mes_wo_attempt a WHERE a.result_id=d.result_id)
              AND EXISTS (SELECT FROM mes_delivery_history h WHERE h.result_id=d.result_id
                  AND h.state=mes_delivery_state_code('NEEDS_REVIEW') AND h.detail LIKE 'Shared Twin history contains%')
              AND EXISTS (SELECT FROM mes_delivery_history h WHERE h.result_id=d.result_id
                  AND h.state=mes_delivery_state_code('QUEUED') AND h.detail LIKE 'History checked.%')
              AND NOT EXISTS (SELECT FROM mes_delivery_history h WHERE h.result_id=d.result_id
                  AND (h.destination IS NOT NULL OR h.state NOT IN (
                      mes_delivery_state_code('WAITING_PROFILE'),mes_delivery_state_code('NEEDS_REVIEW'),
                      mes_delivery_state_code('QUEUED'),mes_delivery_state_code('SENDING'),mes_delivery_state_code('UNVERIFIED'))
                    OR (h.state=mes_delivery_state_code('SENDING') AND h.detail IS NOT NULL)
                    OR (h.state=mes_delivery_state_code('UNVERIFIED') AND h.detail IS DISTINCT FROM d.detail)))
            """, token);

    // Schedule history checks only. A prepared destination is never permission to resend.
    public async Task<int> ScheduleTwinChecksAsync(CancellationToken token)
    {
        var recovered = await RecoverInterruptedTwinsAsync(null, token);
        return recovered + await db.Database.ExecuteSqlRawAsync("""
            UPDATE mes_delivery d SET next_retry_at=now(),updated_at=now(),
                detail=left(d.detail, 900) || ' WO detail recheck requested.'
            WHERE d.state=mes_delivery_state_code('NEEDS_REVIEW') AND d.next_retry_at IS NULL
              AND NOT EXISTS (SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL)
              AND d.detail LIKE 'Shared Twin history contains barcodes with an unknown F/R side.%'
              AND NOT EXISTS (SELECT FROM mes_wo_attempt a WHERE a.result_id=d.result_id)
              AND NOT EXISTS (SELECT FROM mes_delivery_history h WHERE h.result_id=d.result_id
                  AND h.detail LIKE '%WO detail recheck requested.%')
              AND EXISTS (
                  SELECT FROM work_orders w JOIN work_order_part_targets t ON t.work_order_id=w."Id"
                  JOIN part_catalogs c ON c.part_no=t.part_no
                  WHERE w."WorkOrderNumber"=d.wo AND t.lookup_status=2 AND c.source='WO_DETAIL'
                    AND c.part_name ILIKE 'ROTOR ASSY%')
            """, token);

    }

    public async Task RetryDueAsync(CancellationToken token)
    {
        var wo = await db.Database.SqlQueryRaw<string>("""
            SELECT wo AS "Value" FROM mes_delivery d
            WHERE state=mes_delivery_state_code('NEEDS_REVIEW') AND next_retry_at<=now()
            AND NOT EXISTS (SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL)
            AND NOT
            """ + " " + ProtectedFailure + " ORDER BY next_retry_at LIMIT 1").FirstOrDefaultAsync(token);
        if (wo != null) await RunAsync(token, wo, true);
    }

    public async Task<Summary> RunAsync(CancellationToken token, string? workOrder = null, bool dueOnly = false,
        long? resultId = null, DateTimeOffset? expected = null)
    {
        if (!dueOnly && resultId == null) await RecoverInterruptedTwinsAsync(workOrder, token);
        var failures = await db.Database.SqlQuery<Failure>($"""
            SELECT result_id AS "Id", wo AS "Wo", process AS "Process", barcode AS "Barcode",
                   state AS "State", result AS "Result", received_at AS "Received", updated_at AS "Updated",detail AS "Detail"
            FROM mes_delivery_read d WHERE state IN ('GROUP_NOT_FOUND','SEND_FAILED','NEEDS_REVIEW','UNVERIFIED')
              AND (NOT EXISTS (SELECT FROM mes_failure_visibility h
                  WHERE h.result_id=d.result_id AND h.restored_at IS NULL))
              AND ({workOrder}::text IS NULL OR wo={workOrder})
              AND ({resultId}::bigint IS NULL OR (result_id={resultId} AND updated_at={expected} AND state='UNVERIFIED'))
              AND (NOT {dueOnly} OR (state='NEEDS_REVIEW' AND result_id IN
                  (SELECT result_id FROM mes_delivery WHERE next_retry_at<=now())))
            ORDER BY wo,process,result_id
            """).ToListAsync(token);
        RotorMonitor.Api.Contracts.MesTestDataRow[]? serialHistory = null;
        var confirmed = 0;
        var queued = 0;
        var skipped = 0;
        var errors = new List<string>();
        var reasons = new Dictionary<string, int>();
        void Hold(string reason) => reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
        var excluded = await db.Database.SqlQueryRaw<long>("""
            SELECT result_id AS "Value" FROM mes_delivery d WHERE result_id=ANY({0})
              AND
            """ + " " + ProtectedFailure, failures.Select(x => x.Id).ToArray()).ToListAsync(token);
        var protectedIds = excluded.ToHashSet();
        foreach (var id in protectedIds) Hold("Work order rejected or duplicate barcode");
        foreach (var order in failures.Where(x => !protectedIds.Contains(x.Id)).GroupBy(x => x.Wo))
        {
            RotorMonitor.Api.Contracts.MesTestDataRow[] rows;
            System.Text.Json.JsonElement yieldData;
            string? twinBlocker = null;
            var checkTwin = order.Any(x => x.SharedTwin) && !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM rotor_quota WHERE wo={order.Key}) AS "Value"
                """).SingleAsync(token);
            var wo = checkTwin ? await db.WorkOrders.AsNoTracking()
                .SingleOrDefaultAsync(x => x.WorkOrderNumber == order.Key, token) : null;
            try
            {
                yieldData = System.Text.Json.JsonSerializer.SerializeToElement(
                    await profiles.DiscoverAsync(order.Key, null, token, allowEmpty: true));
                var start = order.Min(x => x.Received);
                if (wo != null && (wo.FirstResultAt ?? wo.CreatedAt) < start) start = wo.FirstResultAt ?? wo.CreatedAt;
                rows = await profiles.ReadTestHistoryAsync(order.Key, start, token);
                if (checkTwin)
                    twinBlocker = wo == null ? "Shared Twin history contains no matching local WO." :
                        (await profiles.AnalyzeRotorHistoryAsync(wo, rows, token)).Blocker();
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is ModelProfileException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
            {
                var cause = ex switch
                {
                    ModelProfileException problem => problem.Message,
                    OperationCanceledException => "MES history timed out.",
                    HttpRequestException => "MES history connection failed.",
                    _ => "Invalid MES history response."
                };
                if (ex is OperationCanceledException or HttpRequestException or ModelProfileException { StatusCode: >= 500 } || dueOnly)
                {
                    var retryIds = order.Where(x => !x.SharedTwin && x.State == "NEEDS_REVIEW").Select(x => x.Id).ToArray();
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE mes_delivery SET next_retry_at=now()+interval '5 minutes'
                        WHERE (NOT EXISTS (SELECT FROM mes_failure_visibility h WHERE h.result_id=mes_delivery.result_id AND h.restored_at IS NULL)) AND result_id=ANY({retryIds}) AND state=mes_delivery_state_code('NEEDS_REVIEW')
                        """, token);
                }
                var failedTwin = order.Where(x => x.SharedTwin).ToArray();
                if (failedTwin.Length > 0)
                {
                    var message = $"Shared Twin history contains unverified data. {cause}";
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE mes_delivery d SET detail={message}, next_retry_at=now()+interval '5 minutes',
                            updated_at=CASE WHEN detail IS DISTINCT FROM {message} THEN now() ELSE updated_at END
                        FROM unnest({failedTwin.Select(x => x.Id).ToArray()}::bigint[],
                            {failedTwin.Select(x => x.Updated).ToArray()}::timestamptz[]) old(id,stamp)
                        WHERE d.result_id=old.id AND d.updated_at=old.stamp AND state=mes_delivery_state_code('NEEDS_REVIEW')
                        AND d.detail LIKE 'Shared Twin history contains%'
                        AND (NOT EXISTS (SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL))
                        """, token);
                }
                errors.Add($"WO {order.Key}: {cause}");
                skipped += order.Count();
                continue;
            }
            if (resultId.HasValue) serialHistory = rows;
            var history = rows.ToLookup(x => x.SerialNumber?.Trim(), StringComparer.OrdinalIgnoreCase);
            var incomplete = rows.Any(x => string.IsNullOrWhiteSpace(x.SerialNumber));
            foreach (var batch in order.GroupBy(x => x.Process))
            {
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                var key = $"mes-delivery:{order.Key}:{batch.Key}";
                if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended({key},0)) AS \"Value\"").SingleAsync(token))
                {
                    skipped += batch.Count();
                    continue;
                }
                var allowed = await profiles.ActiveGroupsAsync(batch.Key, token);
                // Freeze corroborating evidence before reconciling this batch.
                var known = await db.Database.SqlQuery<KnownRoute>($"""
                    SELECT DISTINCT part AS "Part",destination::jsonb->>'Line' AS "Line",
                        destination::jsonb->>'Group' AS "GroupName",destination::jsonb->>'Station' AS "Station"
                    FROM mes_delivery_read WHERE wo={order.Key} AND process={batch.Key}
                        AND state='SENT' AND destination IS NOT NULL AND part IS NOT NULL
                    """).ToListAsync(token);
                var ids = batch.Select(x => x.Id).ToArray();
                var pieces = await db.ProductionResultEvents.AsNoTracking()
                    .Where(x => ids.Contains(x.Id) && x.Disposition == "PRODUCTION")
                    .Select(x => new { x.Id, x.WorkOrderRefId, x.LineName, x.PartNo, x.PartName, Model = x.WorkOrderRecord!.Model })
                    .ToDictionaryAsync(x => x.Id, token);
                var catalog = batch.Key == ProductionProcesses.ActiveBalance && pieces.Count > 0
                    ? await RotorPartLookup.LoadAsync(db, pieces.Values.First().WorkOrderRefId, token)
                    : new Dictionary<string,string>();
                var models = pieces.Values.Select(x => x.Model).Distinct().ToArray();
                var routes = await db.ModelProfileRoutes.AsNoTracking()
                    .Where(x => x.IsActive && x.ModelProfile!.Status == "CONFIRMED" &&
                        x.ModelProfile.ProcessType == batch.Key && models.Contains(x.ModelProfile.ModelName))
                    .Select(x => new { x.ModelProfile!.ModelName, x.LineName, x.PartNoCondition,
                        Group = x.GroupNameFallback ?? x.MesGroup!.GroupName, x.StationName, x.SectionName })
                    .ToListAsync(token);
                var otherGroups = (await db.MesGroupCatalog.AsNoTracking()
                    .Where(x => x.Status == "ACTIVE" && x.ProcessType != null && x.ProcessType != batch.Key)
                    .Select(x => x.GroupName).ToListAsync(token)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE mes_delivery SET next_retry_at=NULL WHERE (NOT EXISTS (SELECT FROM mes_failure_visibility h WHERE h.result_id=mes_delivery.result_id AND h.restored_at IS NULL)) AND result_id=ANY({ids})
                    AND state=mes_delivery_state_code('NEEDS_REVIEW') AND next_retry_at IS NOT NULL
                    """, token);
                foreach (var item in batch)
                {
                    if (string.IsNullOrWhiteSpace(item.Barcode) || item.Result == "NG")
                    {
                        Hold("Excluded result or missing barcode");
                        continue;
                    }
                    var current = await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT 1 FROM mes_delivery WHERE result_id={item.Id}
                            AND (NOT EXISTS (SELECT FROM mes_failure_visibility h
                                WHERE h.result_id={item.Id} AND h.restored_at IS NULL))
                            AND updated_at={item.Updated} AND state=mes_delivery_state_code({item.State})) AS "Value"
                        """).SingleAsync(token);
                    if (!current) { skipped++; continue; }
                    if (!pieces.TryGetValue(item.Id, out var piece) || await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT 1 FROM mes_delivery_read WHERE wo={item.Wo} AND process={item.Process}
                            AND result_id<>{item.Id} AND upper(trim(barcode))=upper(trim({item.Barcode}))) AS "Value"
                        """).SingleAsync(token))
                    {
                        Hold("Missing production result or duplicate local barcode");
                        continue;
                    }
                    var attempts = await db.Database.SqlQuery<Attempt>($"""
                        SELECT a.id AS "Id",r.id AS "RouteId",r.group_name AS "GroupName",r.station AS "Station",
                               r.section AS "Section",p.line AS "Line",mes_attempt_state_name(a.state) AS "State",
                               a.http_status AS "Status",a.response AS "Response",a.before_quantity AS "BeforeQuantity"
                        FROM mes_wo_attempt a JOIN mes_wo_route r ON r.id=a.route_id
                        JOIN mes_wo_plan p ON p.id=r.plan_id WHERE a.result_id={item.Id}
                        """).ToListAsync(token);
                    // A queued destination can be copied into SENDING by the worker before
                    // a route is reserved. Only release known pre-send failures without a send intent.
                    var preparedOnly = attempts.Count == 0 && item.State == "NEEDS_REVIEW" &&
                        await db.Database.SqlQuery<bool>($"""
                            SELECT EXISTS(SELECT 1 FROM mes_delivery_history WHERE result_id={item.Id}
                                AND state=mes_delivery_state_code('QUEUED') AND detail LIKE 'Destination prepared.%')
                            AND NOT EXISTS(SELECT 1 FROM mes_delivery_history WHERE result_id={item.Id}
                                AND (state NOT IN (mes_delivery_state_code('QUEUED'),mes_delivery_state_code('SENDING'),
                                    mes_delivery_state_code('NEEDS_REVIEW'),mes_delivery_state_code('WAITING_PROFILE'))
                                    OR (state=mes_delivery_state_code('SENDING') AND detail IS NOT NULL)))
                            AND EXISTS(SELECT 1 FROM mes_delivery WHERE result_id={item.Id} AND
                                (detail LIKE 'No eligible destination remains%' OR detail LIKE 'Shared Twin history contains%'))
                            AS "Value"
                            """).SingleAsync(token);
                    var records = history[item.Barcode.Trim()]
                        .Where(x => allowed.Contains(x.GroupName?.Trim() ?? "") ||
                            !otherGroups.Contains(x.GroupName?.Trim() ?? "")).ToArray();
                    if (records.Length == 0)
                    {
                        if (item.SharedTwin && twinBlocker != null && item.State == "NEEDS_REVIEW" && attempts.Count == 0)
                        {
                            await db.Database.ExecuteSqlInterpolatedAsync($"""
                                UPDATE mes_delivery SET detail={twinBlocker},next_retry_at=now()+interval '15 minutes',
                                    updated_at=CASE WHEN detail IS DISTINCT FROM {twinBlocker} THEN now() ELSE updated_at END
                                WHERE result_id={item.Id} AND state=mes_delivery_state_code('NEEDS_REVIEW')
                                  AND updated_at={item.Updated}
                                """, token);
                            Hold(twinBlocker);
                            continue;
                        }
                        // Only untouched production pieces can return to the normal hourly queue.
                        if (item.State != "NEEDS_REVIEW" || attempts.Count != 0 || incomplete || allowed.Count == 0 ||
                            item.Detail?.StartsWith("Barcode already recorded in MES.", StringComparison.Ordinal) == true)
                        {
                            Hold(incomplete ? "Incomplete MES barcode history" : allowed.Count == 0
                                ? "No active catalog group" : "Prior delivery requires verification");
                            continue;
                        }
                        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                            UPDATE mes_delivery SET state=mes_delivery_state_code('QUEUED'),updated_at=now(),
                                next_retry_at=NULL,destination=NULL,detail='History checked. Waiting for hourly delivery.'
                            WHERE result_id={item.Id} AND (destination IS NULL OR {preparedOnly})
                              AND EXISTS (SELECT 1 FROM production_result_events WHERE "Id"={item.Id} AND "Disposition"=1)
                              AND ({preparedOnly} OR NOT EXISTS (SELECT 1 FROM mes_delivery_history WHERE result_id={item.Id}
                                  AND destination IS NOT NULL))
                            """, token);
                        if (changed == 1) queued++;
                        else Hold("Prior destination or missing production result");
                        continue;
                    }
                    var side = RotorPartRules.Classify(catalog.TryGetValue(piece.PartNo?.Trim() ?? "", out var name) ? name : piece.PartName);
                    var matches = records.Where(row => allowed.Contains(row.GroupName?.Trim() ?? ""))
                        .DistinctBy(row => (row.GroupName, row.LineName, row.StationName, row.Result,
                            row.PartNo, row.ModelName, row.LogId, row.TestDate)).ToArray();
                    if (matches.Length == 0)
                    {
                        Hold("Barcode exists outside active catalog groups");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(piece.LineName) || matches.Any(row =>
                        !Same(row.LineName, piece.LineName) || !Same(row.Result, item.Result) ||
                        string.IsNullOrWhiteSpace(row.StationName) ||
                        (!string.IsNullOrWhiteSpace(row.PartNo) && !Same(row.PartNo, piece.PartNo)) ||
                        (!string.IsNullOrWhiteSpace(row.ModelName) && !Same(row.ModelName, piece.Model)) ||
                        (Same(row.GroupName, "ROTOR_BALANCE_F") && side != RotorPartKind.Front) ||
                        (Same(row.GroupName, "ROTOR_BALANCE_R") && side != RotorPartKind.Rear)))
                    {
                        Hold("MES line, station, result, model, part or side mismatch");
                        continue;
                    }
                    bool Corroborated(RotorMonitor.Api.Contracts.MesTestDataRow row) =>
                        known.Any(k => Same(k.Part, piece.PartNo) && Same(row.LineName, k.Line) &&
                            Same(row.GroupName, k.GroupName) && Same(row.StationName, k.Station));
                    var allMatches = matches;
                    var supported = matches.Where(Corroborated).ToArray();
                    if (supported.Length == 1 && matches.Length > 1 &&
                        matches.Count(x => Same(x.GroupName, supported[0].GroupName)) == 1)
                        matches = supported;
                    // Barcode reconciliation identifies a piece, never a valid WO group on its own.
                    bool HasYield(string? group, int? before) =>
                        yieldData.TryGetProperty("totals", out var totals) &&
                        Same(yieldData.GetProperty("modelName").GetString(), piece.Model) &&
                        totals.EnumerateObject().Any(g => Same(group, g.Name) &&
                            g.Value.GetProperty(item.Result == "FAIL" ? "fail" : "pass") is { ValueKind: System.Text.Json.JsonValueKind.Number } value &&
                            value.TryGetInt32(out var qty) && qty > Math.Max(0, before ?? 0));
                    // A completed multi-group trial is one durable attempt. Resolve its
                    // actual destination, never assume that the first route won.
                    var trial = attempts.FirstOrDefault(a => a.Response?.StartsWith("TwinDiscoveryV1:", StringComparison.Ordinal) == true);
                    var probes = WorkOrderDeliveryPlanService.TrialEvidence(trial?.Response);
                    if (trial != null)
                    {
                        var winners = probes.Where(p => HasYield(p.Route.Group, p.Baseline)).ToArray();
                        // A late yield can arrive after MES has recorded both destinations.
                        // Only collapse exact, distinct trial stations to the unique yield winner.
                        if (winners.Length == 1 && allMatches.Length > 1)
                        {
                            matches = allMatches;
                            if (matches.All(row => probes.Any(p => Same(p.Route.Group, row.GroupName) &&
                                Same(p.Route.Station, row.StationName) && p.Reply != null &&
                                ModelProfileService.DeliveryState(p.Reply) == "SENT")) &&
                                matches.Select(row => row.GroupName!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == matches.Length)
                                matches = matches.Where(row => Same(row.GroupName, winners[0].Route.Group)).ToArray();
                        }
                        if (trial.State != "UNKNOWN" || incomplete || matches.Length != 1 || winners.Length != 1 ||
                            item.Detail?.Contains("possible double counting", StringComparison.OrdinalIgnoreCase) == true ||
                            probes.Any(p => p.Reply == null || ModelProfileService.DeliveryState(p.Reply) != "SENT" &&
                                p.Reply.Status is not (400 or 422)) ||
                            ModelProfileService.DeliveryState(winners[0].Reply!) != "SENT")
                        {
                            Hold("Discovery needs one confirmed group and one matching serial");
                            continue;
                        }
                        var winner = winners[0];
                        attempts[attempts.IndexOf(trial)] = trial with { RouteId = winner.Route.Id,
                            GroupName = winner.Route.Group, Station = winner.Route.Station,
                            Section = winner.Route.Section, BeforeQuantity = winner.Baseline };
                    }
                    var possible = (from row in matches
                        from candidate in attempts
                        where (candidate.State != "REJECTED" || Acknowledged(candidate)) &&
                            Same(row.GroupName, candidate.GroupName) && Same(row.LineName, candidate.Line) &&
                            (Same(row.StationName, candidate.Station) ||
                                (Acknowledged(candidate) && Corroborated(row) && Same(row.StationName, row.GroupName)))
                        select (Attempt: candidate, Row: row)).ToArray();
                    MesTrialStation station;
                    if (attempts.Count == 0)
                    {
                        if (item.State != "NEEDS_REVIEW" || incomplete || string.IsNullOrWhiteSpace(piece.PartNo) ||
                            !preparedOnly && await db.Database.SqlQuery<bool>($"""
                                SELECT EXISTS(SELECT 1 FROM mes_delivery_history WHERE result_id={item.Id}
                                    AND destination IS NOT NULL) AS "Value"
                                """).SingleAsync(token))
                        {
                            Hold("Prior destination or incomplete production evidence");
                            continue;
                        }
                        var preferred = (from row in matches
                            from route in routes
                            where Same(route.ModelName, piece.Model) && Same(route.LineName, piece.LineName) &&
                                Same(route.PartNoCondition, piece.PartNo) && Same(row.GroupName, route.Group) &&
                                Same(row.StationName, route.StationName)
                            select (Row: row, route.SectionName)).Distinct().ToArray();
                        if (matches.Length > 1 && preferred.Length != 1)
                        {
                            Hold("Multiple MES records without a unique profile match");
                            continue;
                        }
                        var observed = preferred.Length == 1 ? preferred[0].Row : matches[0];
                        if (!HasYield(observed.GroupName, null)) { Hold("Group absent from MES yield"); continue; }
                        station = new(piece.LineName, preferred.Length == 1 ? preferred[0].SectionName ?? "" : "",
                            observed.GroupName!.Trim(), observed.StationName!.Trim());
                    }
                    else
                    {
                        if (possible.Length != 1 || attempts.Any(a => a.State != "REJECTED" && a.Id != possible[0].Attempt.Id))
                        {
                            Hold("No unique matching delivery attempt");
                            continue;
                        }
                        var (attempt, observed) = possible[0];
                        if (!HasYield(attempt.GroupName, attempt.BeforeQuantity)) { Hold("Group not confirmed by MES yield"); continue; }
                        var linked = await db.Database.SqlQuery<bool>($"""
                            SELECT EXISTS(SELECT FROM mes_delivery WHERE result_id={item.Id} AND destination ? 'ReviewProbeId') AS "Value"
                            """).SingleAsync(token);
                        if (linked)
                        {
                            Hold("The original serial now has yield. Review both destinations before changing the verified route");
                            continue;
                        }
                        var exactStation = Same(observed.StationName, attempt.Station);
                        station = new(attempt.Line, exactStation ? attempt.Section : "", attempt.GroupName, observed.StationName!.Trim());
                        var service = new WorkOrderDeliveryPlanService(db, profiles);
                        var parentGroup = await service.ParentGroupAsync(item.Wo,item.Process,item.Id,token);
                        if (parentGroup != null && (!exactStation || Same(parentGroup,attempt.GroupName) ||
                            item.Detail?.StartsWith("Conflicting yield during alternate trial.",StringComparison.Ordinal) == true ||
                            yieldData.GetProperty("totals").EnumerateObject().Any(g => allowed.Contains(g.Name) && !Same(g.Name,attempt.GroupName))))
                        {
                            Hold("Conflicting alternate trial. Review both serials");
                            continue;
                        }
                        var plan = await service.FindPlanAsync(item.Wo, item.Process, piece.PartNo!, piece.LineName!, token);
                        var route = plan == null ? null : (await service.RoutesAsync(plan.Id, token)).SingleOrDefault(r =>
                            r.Id == attempt.RouteId && Same(r.Group, attempt.GroupName) && Same(r.Station, attempt.Station));
                        if (route == null || plan == null || incomplete)
                        {
                            Hold("Incomplete evidence or changed route");
                            continue;
                        }
                        var tried = probes.Select(p => p.Route.Id).ToArray();
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            UPDATE mes_wo_attempt SET route_id={route.Id},before_quantity={attempt.BeforeQuantity},
                                state=mes_attempt_state_code('ACCEPTED'),updated_at=now() WHERE id={attempt.Id};
                            UPDATE mes_wo_route SET verified=false,rejected=true WHERE plan_id={plan.Id}
                                AND id=ANY({tried}) AND id<>{route.Id};
                            UPDATE mes_wo_route SET verified=true,rejected=false WHERE id={attempt.RouteId} AND {exactStation};
                            """, token);
                        if (exactStation && item.State == "UNVERIFIED" && !route.Verified)
                        {
                            var original = await db.ProductionResultEvents.AsNoTracking().Include(x => x.WorkOrderRecord)
                                .SingleAsync(x => x.Id == item.Id, token);
                            await service.SaveProfileAsync(original, plan, route, token);
                        }
                    }
                    var destination = System.Text.Json.JsonSerializer.Serialize(station);
                    var detail = attempts.Count == 0 ? "Confirmed from MES history without a local send."
                        : "Confirmed by MES yield and barcode history.";
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE mes_delivery SET state=mes_delivery_state_code('SENT'),destination={destination}::jsonb,
                            detail={detail},updated_at=now(),next_retry_at=NULL WHERE result_id={item.Id};
                        """, token);
                    if ((side is RotorPartKind.Front or RotorPartKind.Rear) && !RotorPartRules.IsSplit(station.Group))
                    {
                        var code = side == RotorPartKind.Front ? "F" : "R";
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            INSERT INTO rotor_quota_piece(wo,barcode,side,state)
                            SELECT wo,{item.Barcode},{code},'history' FROM rotor_quota WHERE wo={item.Wo}
                            ON CONFLICT(wo,barcode) DO NOTHING
                            """, token);
                    }
                    await new RotorQuotaService(db).FinishAsync(item.Wo, item.Barcode, RotorPartRules.IsSplit(station.Group) ? "full" : "accepted");
                    confirmed++;
                }
                await transaction.CommitAsync(token);
            }
        }
        return new(failures.Count, confirmed, queued, failures.Count - confirmed - queued - skipped, skipped, errors.ToArray(),
            reasons.Select(pair => $"{pair.Key}: {pair.Value}").ToArray()) { SerialHistory = serialHistory };
    }

    private static bool Acknowledged(Attempt attempt) =>
        ModelProfileService.DeliveryState(new(attempt.Status, WorkOrderDeliveryPlanService.Acknowledgement(attempt.Response) ?? "", false)) == "SENT";

    private static bool Same(string? actual, string? expected) =>
        string.Equals(actual?.Trim(), expected?.Trim(), StringComparison.OrdinalIgnoreCase);
}
