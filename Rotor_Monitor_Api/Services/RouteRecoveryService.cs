using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Services;

// The same WO/process advisory lock serializes worker, manual sends and history rechecks.
// No HTTP call is made while a database transaction is open.
public sealed class RouteRecoveryService(RotorMonitorDbContext db, ModelProfileService profiles)
{
    public sealed record Request(DateTimeOffset UpdatedAt, MesTrialStation Station);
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

    public async Task<object> PreviewAsync(long id, CancellationToken token)
    {
        var item = await CandidateAsync(id, token);
        var model = await db.ProductionResultEvents.Where(x => x.Id == id)
            .Select(x => x.WorkOrderRecord!.Model).SingleAsync(token);
        var currentRoutes = await db.ModelProfileRoutes.AsNoTracking()
            .Where(x => x.ModelProfile!.ModelName == model && x.ModelProfile.ProcessType == item.Process
                && x.IsActive && (x.LineName == null || x.LineName == item.Line)
                && (x.PartNoCondition == null || x.PartNoCondition == item.Part))
            .OrderBy(x => x.Id).Select(x => new { Group = x.GroupNameFallback ?? x.MesGroup!.GroupName,
                x.StationName, x.RouteCode, x.StepSequence }).ToArrayAsync(token);
        var stations = (await profiles.TrialStationsAsync(id, token, configuring: true))
            .DistinctBy(x => x.Group).ToArray();
        var draft = await db.Database.SqlQuery<string>($"""
            SELECT draft::text AS "Value" FROM mes_route_recovery WHERE result_id={id} ORDER BY id DESC LIMIT 1
            """).FirstOrDefaultAsync(token);
        return new { model, item.Line, item.Matching, item.UpdatedAt, stations, currentRoutes,
            draft = draft == null ? null : JsonSerializer.Deserialize<MesTrialStation>(draft) };
    }

    public async Task<object> RunAsync(long id, Request input, string actor, CancellationToken token)
    {
        if (input.Station == null) throw new ModelProfileException("Select a station.", 400);
        input = input with { UpdatedAt = input.UpdatedAt.ToUniversalTime() };
        var item = await CandidateAsync(id, token);
        if (item.UpdatedAt != input.UpdatedAt) throw Stale();
        var key = $"mes-delivery:{item.Wo}:{item.Process}";
        await db.Database.OpenConnectionAsync(token);
        var locked = false;
        try
        {
            locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock(hashtextextended({key},0)) AS \"Value\"").SingleAsync(token);
            if (!locked) throw new ModelProfileException("This WO is already being processed. Refresh before retrying.", 409);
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
        finally
        {
            if (locked) await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_unlock(hashtextextended({key},0))", CancellationToken.None);
            await db.Database.CloseConnectionAsync();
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
