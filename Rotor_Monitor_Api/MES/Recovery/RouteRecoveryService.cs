using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

// The same WO/process advisory lock serializes worker, manual sends and history rechecks.
// No HTTP call is made while a database transaction is open.
public sealed class RouteRecoveryService(RotorMonitorDbContext db, ModelProfileService profiles)
{
    public sealed record Request(DateTimeOffset UpdatedAt, MesTrialStation Station, bool QueueOnly = false);
    public sealed record Trial(Request Input, string Actor);
    private sealed record Candidate(string Wo, string Process, string Part, string Line, DateTimeOffset UpdatedAt, int Matching);
    private static ModelProfileException Stale() => new("This failure changed or is no longer eligible. Refresh and review it again.", 409);

    private async Task<Candidate> CandidateAsync(long id, CancellationToken token) =>
        await db.Database.SqlQuery<Candidate>($"""
            SELECT f.wo AS "Wo",d.process AS "Process",f.part AS "Part",f.line AS "Line",f.updated_at AS "UpdatedAt",
                (SELECT count(*)::int FROM mes_fixable_route p WHERE p.wo=f.wo AND p.process=f.process
                    AND p.part=f.part AND p.line=f.line AND p.detail=f.detail) AS "Matching"
            FROM mes_fixable_route f JOIN mes_delivery_read d USING(result_id) WHERE f.result_id={id}
            """).SingleOrDefaultAsync(token) ?? throw Stale();

    public const string QueuedDetail = "Manual route selected. Waiting for the hourly MES probe.";
    public sealed record RecheckRequest(DateTimeOffset UpdatedAt);
    private sealed record Review(string Wo, string Process, string Part, string Line, DateTimeOffset UpdatedAt,
        string Mode, DateTimeOffset? LockedUntil, string? LastGroup, string? LastStation, int? HttpStatus, int Checks);

    // A historical MO rejection is a definite non-send, but never permission to bypass a live lock.
    private async Task<Review> ReviewAsync(long id, CancellationToken token) =>
        await db.Database.SqlQuery<Review>($"""
            SELECT d.wo AS "Wo",v.process AS "Process",v.part AS "Part",e."LineName" AS "Line",
                d.updated_at AS "UpdatedAt",l.next_retry_at AS "LockedUntil",
                d.destination->>'Group' AS "LastGroup",d.destination->>'Station' AS "LastStation",
                last_attempt.http_status AS "HttpStatus",coalesce(last_attempt.verification_checks,0) AS "Checks",
                CASE WHEN v.state='UNVERIFIED' THEN 'VERIFY'
                  WHEN EXISTS(SELECT FROM mes_fixable_route f WHERE f.result_id=d.result_id)
                    THEN CASE WHEN l.wo IS NULL THEN 'TRIAL' ELSE 'LOCKED' END
                  WHEN d.next_retry_at IS NULL AND d.detail LIKE 'No active catalog group with a usable station on %'
                    AND last_attempt.id IS NOT NULL AND NOT EXISTS (
                        SELECT FROM mes_wo_attempt a WHERE a.result_id=d.result_id
                          AND (a.state<>mes_attempt_state_code('REJECTED') OR a.http_status IS DISTINCT FROM 400
                            OR coalesce(a.response,'') NOT ILIKE '%MO IS NOT INLINE OR CLOSED%'))
                    THEN 'QUEUE'
                  ELSE 'HOLD' END AS "Mode"
            FROM mes_delivery d JOIN mes_delivery_read v USING(result_id)
            JOIN production_result_events e ON e."Id"=d.result_id
            LEFT JOIN mes_delivery_locks l ON l.wo=d.wo AND l.process=d.process
            LEFT JOIN LATERAL (SELECT id,http_status,verification_checks FROM mes_wo_attempt
                WHERE result_id=d.result_id ORDER BY id DESC LIMIT 1) last_attempt ON true
            WHERE d.result_id={id} AND v.state IN ('NEEDS_REVIEW','UNVERIFIED')
              AND d.result IN (1,2) AND e."Disposition"=1 AND btrim(e."PartNo")<>'' AND btrim(e."LineName")<>''
              AND NOT EXISTS(SELECT FROM mes_failure_visibility h WHERE h.result_id=d.result_id AND h.restored_at IS NULL)
            """).SingleOrDefaultAsync(token) ?? throw Stale();

    public async Task<object> RecheckAsync(long id, RecheckRequest input, CancellationToken token)
    {
        var review = await ReviewAsync(id, token);
        if (review.Mode != "VERIFY" || review.UpdatedAt != input.UpdatedAt) throw Stale();
        var summary = await new MesDeliveryRecheckService(db, profiles)
            .RunAsync(token, review.Wo, resultId: id, expected: review.UpdatedAt);
        if (summary.Total == 0) throw Stale();
        var confirmed = summary.Confirmed == 1;
        var reason = summary.Errors.FirstOrDefault() ?? summary.Reasons.FirstOrDefault()
            ?? "The order is busy or has changed. Refresh the list.";
        return new { state = confirmed ? "SENT" : "UNVERIFIED", queued = 0,
            detail = confirmed ? "Confirmed by serial history and group yield. No resend."
                : $"No resend. {reason}" };
    }

    private async Task<object> QueueAsync(long id, Request input, string actor, Review review, CancellationToken token)
    {
        var stations = (await profiles.TrialStationsAsync(id, token, configuring: true))
            .DistinctBy(x => x.Group).ToArray();
        if (!stations.Contains(input.Station) || review.LastGroup != input.Station.Group)
            throw new ModelProfileException("Select the current MES station for the rejected group.", 409);
        var piece = await db.ProductionResultEvents.AsNoTracking().Include(x => x.WorkOrderRecord)
            .SingleAsync(x => x.Id == id, token);
        var wo = piece.WorkOrderRecord!;
        var history = await profiles.ReadTestHistoryAsync(review.Wo, wo.FirstResultAt ?? wo.CreatedAt, token);
        if (history.Any(row => string.IsNullOrWhiteSpace(row.SerialNumber) ||
            string.Equals(row.SerialNumber.Trim(), piece.SerialNumber, StringComparison.OrdinalIgnoreCase)))
            throw new ModelProfileException("MES history is incomplete or already contains this serial. No piece queued.", 409);
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var fresh = await ReviewAsync(id, token);
        if (fresh != review) throw Stale();
        var station = input.Station;
        var draft = JsonSerializer.Serialize(station);
        var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_wo_route r SET station={station.Station},section={station.Section},rejected=false
            FROM mes_wo_plan p WHERE p.id=r.plan_id AND p.work_order_id={piece.WorkOrderRefId}
              AND p.process={ProductionProcessValueConverter.ToCode(review.Process)} AND p.part={review.Part}
              AND p.line={review.Line} AND r.group_name={station.Group} AND r.stop_reason IS NULL
              AND (NOT r.verified OR (r.station={station.Station} AND r.section={station.Section}))
              AND (r.station={station.Station} AND r.section={station.Section} OR NOT EXISTS (
                  SELECT FROM mes_wo_attempt a WHERE a.route_id=r.id AND a.state<>mes_attempt_state_code('REJECTED')))
            """, token);
        if (affected != 1) throw new ModelProfileException("The group has stopped or has another active attempt. Refresh before editing.", 409);
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH queued AS (
                UPDATE mes_delivery SET state=mes_delivery_state_code('QUEUED'),updated_at=now(),
                    destination={draft}::jsonb,detail={QueuedDetail},next_retry_at=NULL
                WHERE result_id={id} AND updated_at={input.UpdatedAt} AND state=mes_delivery_state_code('NEEDS_REVIEW')
                  AND next_retry_at IS NULL RETURNING result_id
            )
            INSERT INTO mes_route_recovery(result_id,actor,reason,draft,queued)
            SELECT result_id,{actor},{QueuedDetail},{draft}::jsonb,1 FROM queued
            """, token);
        if (changed != 1) throw Stale();
        await tx.CommitAsync(token);
        return new { state = "QUEUED", detail = "Station saved. The hourly worker will check MES before delivery. No piece sent now.", queued = 1 };
    }

    private sealed record TrialInfo(string Group, string? Response, bool Eligible);

    public async Task<object> PreviewAsync(long id, CancellationToken token)
    {
        var review = await ReviewAsync(id, token);
        if (review.Mode == "HOLD") throw Stale();
        var item = review.Mode == "TRIAL" ? await CandidateAsync(id, token) :
            new Candidate(review.Wo, review.Process, review.Part, review.Line, review.UpdatedAt, 1);
        var model = await db.ProductionResultEvents.Where(x => x.Id == id)
            .Select(x => x.WorkOrderRecord!.Model).SingleAsync(token);
        var currentRoutes = await db.ModelProfileRoutes.AsNoTracking()
            .Where(x => x.ModelProfile!.ModelName == model && x.ModelProfile.ProcessType == item.Process
                && x.IsActive && (x.LineName == null || x.LineName == item.Line)
                && (x.PartNoCondition == null || x.PartNoCondition == item.Part))
            .OrderBy(x => x.Id).Select(x => new { Group = x.GroupNameFallback ?? x.MesGroup!.GroupName,
                x.StationName, x.RouteCode, x.StepSequence }).ToArrayAsync(token);
        MesTrialStation[] stations = [];
        string? stationError = null;
        var attempts = await db.Database.SqlQueryRaw<TrialInfo>("""
            SELECT r.group_name AS "Group",a.response AS "Response",
                (a.state=mes_attempt_state_code('UNKNOWN') AND a.http_status=200 AND a.recovery_id IS NULL
                 AND a.verification_checks>=3 AND a.before_quantity IS NOT NULL
                 AND NOT EXISTS(SELECT FROM mes_delivery parent WHERE parent.wo={1} AND
                    (parent.result_id=a.result_id AND parent.destination ? 'ReviewProbeId'
                     OR parent.destination->>'ReviewProbeId'=a.result_id::text))) AS "Eligible"
            FROM mes_wo_attempt a JOIN mes_wo_route r ON r.id=a.route_id
            WHERE a.result_id={0} ORDER BY a.id
            """, id, review.Wo).ToArrayAsync(token);
        var tried = attempts.SelectMany(a => WorkOrderDeliveryPlanService.TrialEvidence(a.Response)
            .Select(p => p.Route.Group).Append(a.Group)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var resume = review.Mode == "VERIFY" && review.LockedUntil == null && attempts.LastOrDefault() is { Eligible: true } ack &&
            WorkOrderDeliveryPlanService.DeliveryStateOf(ack.Response) == "SENT";
        if (review.Mode is "TRIAL" or "QUEUE" || resume)
        {
            try
            {
                stations = (await profiles.TrialStationsAsync(id, token, configuring: true))
                    .Where(s => review.Mode != "QUEUE" || s.Group == review.LastGroup)
                    .DistinctBy(x => x.Group, StringComparer.OrdinalIgnoreCase).ToArray();
                if (resume)
                {
                    var stage = tried.Any(g => RotorPartRules.Stage(g) != int.MaxValue) ? int.MaxValue :
                        stations.Select(s => RotorPartRules.Stage(s.Group)).DefaultIfEmpty(int.MaxValue).Min();
                    stations = stations.Where(s => !tried.Contains(s.Group, StringComparer.OrdinalIgnoreCase) &&
                        (RotorPartRules.Stage(s.Group) == int.MaxValue || RotorPartRules.Stage(s.Group) == stage)).ToArray();
                }
            }
            catch (ModelProfileException ex) { stationError = ex.Message; }
        }
        var draft = await db.Database.SqlQuery<string>($"""
            SELECT draft::text AS "Value" FROM mes_route_recovery WHERE result_id={id} ORDER BY id DESC LIMIT 1
            """).FirstOrDefaultAsync(token);
        return new { model, item.Line, item.Matching, item.UpdatedAt, stations, currentRoutes, stationError, tried,
            review.Mode, review.LockedUntil, review.LastGroup, review.LastStation, review.HttpStatus, review.Checks,
            draft = draft == null ? null : JsonSerializer.Deserialize<MesTrialStation>(draft) };
    }

    public async Task<object> RunAsync(long id, Request input, string actor, CancellationToken token)
    {
        if (input.Station == null) throw new ModelProfileException("Select a station.", 400);
        input = input with { UpdatedAt = input.UpdatedAt.ToUniversalTime() };
        var review = await ReviewAsync(id, token);
        var resume = review.Mode == "VERIFY" && !input.QueueOnly;
        if (review.UpdatedAt != input.UpdatedAt || !resume && review.Mode != (input.QueueOnly ? "QUEUE" : "TRIAL")) throw Stale();
        var key = $"mes-delivery:{review.Wo}:{review.Process}";
        await using var lease = await DeliveryLease.TryAcquireAsync(db, key, token);
        {
            if (lease == null) throw new ModelProfileException("This WO is already being processed. Refresh before retrying.", 409);
            token = lease.Token;
            if (resume)
            {
                await WorkOrderDeliveryPlanService.EnsureManualSendAllowedAsync(db,id,token);
                var next = await new WorkOrderDeliveryPlanService(db, profiles)
                    .ResumeDiscoveryAsync(id, input.UpdatedAt, input.Station, token);
                return new { next.State, next.Detail, queued = 0 };
            }
            if (input.QueueOnly) return await QueueAsync(id, input, actor, review, token);
            var item = await CandidateAsync(id, token);
            if (item.UpdatedAt != input.UpdatedAt) throw Stale();
            await WorkOrderDeliveryPlanService.EnsureManualSendAllowedAsync(db, id, token);
            var current = await CandidateAsync(id, token);
            if (current.UpdatedAt != item.UpdatedAt || current.Wo != item.Wo || current.Process != item.Process) throw Stale();
            var piece = await db.ProductionResultEvents.AsNoTracking().Include(x => x.WorkOrderRecord)
                .SingleAsync(x => x.Id == id, token);
            var wo = piece.WorkOrderRecord!;
            if (await db.ModelProfiles.AnyAsync(x => x.ModelName == wo.Model && x.ProcessType == item.Process && x.Status == "INACTIVE", token))
                throw new ModelProfileException("Activate the model profile before repairing its route.", 409);
            var history = await profiles.ReadTestHistoryAsync(item.Wo, wo.FirstResultAt ?? wo.CreatedAt, token);
            var groups = await profiles.ActiveGroupsAsync(item.Process, token);
            if (history.Any(row => string.Equals(row.SerialNumber?.Trim(), piece.SerialNumber, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(row.GroupName) || groups.Contains(row.GroupName.Trim()))))
                throw new ModelProfileException("This barcode already appears in MES history. Use Recheck before sending.", 409);

            var outcome = await new WorkOrderDeliveryPlanService(db, profiles)
                .ProcessAsync(id, false, token, [input.Station], new Trial(input, actor));
            // A failed preflight never takes ownership. A durable reservation can be
            // recovered by the worker even if the browser disconnects before this update.
            await lease.ConfirmAsync();
            var changed = outcome.Persisted ? 1 : await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_delivery SET state=mes_delivery_state_code({outcome.State}),detail={outcome.Detail},
                    destination=COALESCE({outcome.Destination}::jsonb,destination),updated_at=now(),next_retry_at=NULL
                WHERE result_id={id} AND state IN (mes_delivery_state_code('SENDING'),mes_delivery_state_code('VERIFYING_GROUP'))
                """, CancellationToken.None);
            if (changed == 0) throw new ModelProfileException(outcome.Detail, 409);
            var queued = await db.Database.SqlQuery<int>($"""
                SELECT COALESCE(queued,0) AS "Value" FROM mes_route_recovery WHERE result_id={id} ORDER BY id DESC LIMIT 1
                """).SingleAsync(token);
            return new { outcome.State, outcome.Detail, queued };
        }

    }

    // Only exclude duplicates when requeuing siblings. This cannot confirm a route.
    internal static async Task<string[]> RecordedBarcodesAsync(ModelProfileService profiles,
        WorkOrderDeliveryPlanService.Plan plan, DateTimeOffset start, CancellationToken token)
    {
        var rows = await profiles.ReadTestHistoryAsync(plan.Wo, start, token);
        var active = await profiles.ActiveGroupsAsync(plan.Process, token);
        return rows.Where(x => string.IsNullOrWhiteSpace(x.GroupName) || active.Contains(x.GroupName.Trim()))
            .Select(x => x.SerialNumber?.Trim().ToUpperInvariant() ?? "").Distinct().ToArray();
    }

    // Called inside the profile revision transaction, including delayed worker verification.
    internal static async Task PromoteAsync(RotorMonitorDbContext db, long recovery,
        WorkOrderDeliveryPlanService.Plan plan, WorkOrderDeliveryPlanService.Route route,
        string[] recorded, CancellationToken token)
    {
        var accepted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_wo_attempt SET state=mes_attempt_state_code('ACCEPTED'),updated_at=now()
            WHERE recovery_id={recovery} AND route_id={route.Id} AND state=mes_attempt_state_code('VERIFYING')
            """, token);
        if (accepted != 1) throw Stale();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_wo_route SET verified=(id={route.Id}),rejected=(id<>{route.Id})
            WHERE plan_id={plan.Id} AND (id={route.Id} OR {plan.PartTarget} <= {plan.WoTarget})
            """, token);
        var process = ProductionProcessValueConverter.ToCode(plan.Process);
        var queued = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery d SET state=mes_delivery_state_code('QUEUED'),updated_at=now(),
                detail='Route verified. Waiting for hourly delivery.',next_retry_at=NULL,destination=NULL
            FROM mes_fixable_route f JOIN mes_route_recovery r ON r.id={recovery}
            WHERE d.result_id=f.result_id AND d.updated_at=f.updated_at AND d.next_retry_at IS NULL
                AND d.state=mes_delivery_state_code('NEEDS_REVIEW')
                AND f.wo={plan.Wo} AND f.process={process} AND f.part={plan.Part} AND f.line={plan.Line}
                AND f.detail=r.reason AND f.updated_at<=r.created_at AND f.result_id<>r.result_id
                AND NOT (upper(trim(f.barcode))=ANY({recorded}))
                AND NOT EXISTS (SELECT FROM mes_delivery_read other WHERE other.wo=f.wo
                    AND other.process={plan.Process} AND other.barcode=f.barcode AND other.result_id<>f.result_id
                    AND other.state IN ('SENDING','SENT','VERIFYING_GROUP','SENT_PENDING_PROFILE','UNVERIFIED'))
            """, token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_route_recovery SET confirmed_at=now(),queued={queued} WHERE id={recovery}
            """, token);
    }

    internal static async Task<long> ReserveAsync(RotorMonitorDbContext db, long id, Trial trial, long route,
        int? baseline, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var draft = JsonSerializer.Serialize(trial.Input.Station);
        var ids = await db.Database.SqlQuery<long>($"""
            WITH claimed AS (
                UPDATE mes_delivery d SET state=mes_delivery_state_code('SENDING'),updated_at=now(),
                    attempts=attempts+1,detail='Manual route trial reserved.'
                FROM mes_fixable_route f WHERE d.result_id={id} AND f.result_id=d.result_id
                    AND d.updated_at={trial.Input.UpdatedAt} AND d.state=mes_delivery_state_code('NEEDS_REVIEW')
                    AND d.next_retry_at IS NULL RETURNING d.result_id,f.detail
            ), saved AS (
                INSERT INTO mes_route_recovery(result_id,actor,reason,draft)
                SELECT result_id,{trial.Actor},detail,{draft}::jsonb FROM claimed RETURNING id,result_id
            )
            INSERT INTO mes_wo_attempt(result_id,route_id,state,before_quantity,recovery_id)
            SELECT result_id,{route},mes_attempt_state_code('RESERVED'),{baseline},id FROM saved RETURNING id AS "Value"
            """).ToListAsync(token);
        if (ids.Count != 1) throw Stale();
        await tx.CommitAsync(token);
        return ids[0];
    }
}
