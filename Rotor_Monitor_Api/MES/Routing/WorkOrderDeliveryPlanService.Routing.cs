using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class WorkOrderDeliveryPlanService
{
    private async Task<MesTrialStation[]> RefreshRoutesAsync(long id, ProductionResultEvent result, Plan plan, HashSet<string> history, CancellationToken token,
        long? rejectedProfileRoute = null)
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
        int Preference(MesTrialStation station)
        {
            var index = Array.FindIndex(preferred, name => string.Equals(name, station.Group, StringComparison.OrdinalIgnoreCase));
            return index >= 0 ? index : int.MaxValue;
        }
        var ordered = available.OrderByDescending(x => history.Contains(x.Group)).ThenBy(Preference);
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
                          AND NOT EXISTS (SELECT 1 FROM mes_wo_attempt WHERE route_id={saved.Id}
                            AND (state<>mes_attempt_state_code('REJECTED') OR
                                (({saved.Id} IS DISTINCT FROM {rejectedProfileRoute} OR result_id<>{id})
                                 AND (http_status IS DISTINCT FROM 400 OR coalesce(response,'') NOT ILIKE '%MO IS NOT INLINE OR CLOSED%'))))
                          AND stop_reason IS NULL AND NOT verified
                        """, token);
                continue;
            }
            ordinal++;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO mes_wo_route(plan_id,group_name,section,station,ordinal)
                VALUES({plan.Id},{station.Group},{station.Section},{station.Station},{ordinal}) ON CONFLICT DO NOTHING
                """, token);
        }
        return available;
    }

    internal async Task SaveProfileAsync(ProductionResultEvent result, Plan plan, Route route, CancellationToken token,
        long? recovery = null, string[]? recorded = null)
    {
        await using var tx = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(token) : null;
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
        var previous = profile.Routes.Where(x => x.IsActive && x.PartNoCondition == plan.Part && x.LineName == plan.Line)
            .Select(x => new { group = x.GroupName, station = x.StationName }).ToArray();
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
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery SET updated_at=now(),next_retry_at=NULL,
                detail={ $"Serial recorded in MES. Held without resend. {result.SerialNumber} verified at {route.Group}." }
            WHERE wo={plan.Wo} AND process={ProductionProcessValueConverter.ToCode(plan.Process)}
              AND state=mes_delivery_state_code('UNVERIFIED') AND destination->>'ReviewProbeId'={result.Id.ToString()}
            """, token);
        // Drop backoff inherited from the unresolved first piece. The existing
        // hourly sender still owns quota, locks and all subsequent deliveries.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery d SET next_retry_at=NULL
            WHERE d.wo={plan.Wo} AND d.process={ProductionProcessValueConverter.ToCode(plan.Process)}
              AND d.state=mes_delivery_state_code('WAITING_PROFILE') AND d.next_retry_at IS NOT NULL
              AND d.detail LIKE 'Another piece is awaiting MES verification for this WO/part.%'
            """, token);
        var after = JsonSerializer.Serialize(profile);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO mes_profile_revision(profile_id,wo,work_order_id,before_json,after_json)
            VALUES({profile.Id},{plan.Wo},{result.WorkOrderRefId},{before}::jsonb,{after}::jsonb)
            """, token);
        await TraceAsync(result, plan, route, "PROFILE_SAVED", TraceStatus.Confirmed,
            new { previous, source = recovery.HasValue ? "MANUAL_RECOVERY" : "VERIFICATION" });
        if (tx != null) await tx.CommitAsync(token);
    }
}
