using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class WorkOrderDeliveryPlanService
{
    // One durable intent per result, including both HTTP replies. RESERVED after
    // interruption is deliberately not replayable: the remote write may have won.
    private const string TwinPrefix = "TwinDiscoveryV1:";
    // Retain the wire names of pending twin trials across upgrades. A profile fallback
    // can try the split station first or compare two single-part groups.
    internal sealed record Probe(Route Route, int Baseline, ModelProfileService.DeliveryResponse? Reply = null);
    private sealed record PairedTrial(
        [property: JsonPropertyName("Shared")] Route First,
        [property: JsonPropertyName("Split")] Route Second,
        [property: JsonPropertyName("SharedReply")] ModelProfileService.DeliveryResponse? FirstReply = null,
        [property: JsonPropertyName("SplitReply")] ModelProfileService.DeliveryResponse? SecondReply = null,
        long? Observed = null, int FirstBaseline = 0, int SecondBaseline = 0, Probe[]? Additional = null)
    {
        public Probe[] Probes() => [new(First, FirstBaseline, FirstReply),
            new(Second, SecondBaseline, SecondReply), .. Additional ?? []];
        public string Encode() => TwinPrefix + JsonSerializer.Serialize(this);
    }

    internal static Probe[] TrialEvidence(string? value) =>
        value?.StartsWith(TwinPrefix, StringComparison.Ordinal) == true ? DecodeTwin(value).Probes() : [];

    private static PairedTrial DecodeTwin(string response) =>
        JsonSerializer.Deserialize<PairedTrial>(response[TwinPrefix.Length..])
        ?? throw new ModelProfileException("Missing twin discovery evidence.", 409);

    private async Task<Outcome> StartTwinAsync(ProductionResultEvent result, Plan plan,
        Route[] candidates, CancellationToken token)
    {
        var shared = candidates[0];
        var split = candidates[1];
        // Shared quota and duplicate checks must succeed before the first write.
        await EnsureSharedQuotaAsync(plan, result, token);
        var latest = await ReadYieldAsync(result, token);
        if (latest.Count != 0)
            return new("WAITING_PROFILE", "WO yield changed during discovery. Refreshing before sending.");

        var id = result.Id;
        var trial = new PairedTrial(shared, split, Additional: candidates.Skip(2).Select(r => new Probe(r, 0)).ToArray());
        var attempt = (await db.Database.SqlQuery<long>($"""
            INSERT INTO mes_wo_attempt(result_id,route_id,state,before_quantity,response)
            VALUES({id},{shared.Id},mes_attempt_state_code('RESERVED'),-1,{trial.Encode()})
            RETURNING id AS "Value"
            """).ToListAsync(token)).Single();
        await RecordAsync(id, "SENDING", $"Discovering {string.Join(", ", candidates.Select(c => c.Group))} for one twin piece.",
            JsonSerializer.Serialize(candidates.Select(c => Station(plan, c))));

        ModelProfileService.DeliveryResponse first;
        try
        {
            first = await profiles.SendTrialAsync(id, Station(plan, shared), attempt, shared.Id, token);
        }
        catch (ModelProfileException)
        {
            await AttemptStateAsync(attempt, "REJECTED", null, "Twin preflight rejected before sending.");
            throw;
        }
        await TraceReplyAsync(result, plan, shared, first, null, "DISCOVERY");
        var firstState = ModelProfileService.DeliveryState(first);
        if (firstState == "WAITING_MES_UNLOCK")
            return await ParkLockedAsync(id, attempt, first, plan.Wo, result.SerialNumber);
        if (firstState == "MES_FULL")
            return await StopGroupAsync(result, plan, shared, attempt, firstState, first);
        if (first.Status is 401 or 403 or 429)
        {
            await AttemptStateAsync(attempt, "REJECTED", first.Status, first.Body);
            await new RotorQuotaService(db).FinishAsync(plan.Wo, result.SerialNumber, "full");
            return new("WAITING_PROFILE", $"MES returned HTTP {first.Status}. Waiting for access.");
        }

        trial = trial with { FirstReply = first };
        if (firstState != "SENT" && first.Status is not (400 or 422))
            return await HoldPairAsync(result, plan, attempt, trial, "First request uncertain. No second request or resend.");

        // Persist the first reply before authorizing the one distinct second request.
        await AttemptStateAsync(attempt, "RESERVED", first.Status, trial.Encode());
        return await SendSecondAsync(result, plan, attempt, trial, token);
    }

    private async Task<Outcome> SendSecondAsync(ProductionResultEvent result, Plan plan, long attempt,
        PairedTrial trial, CancellationToken token)
    {
        var id = result.Id;
        // Commit each reply before starting another distinct destination. A crash leaves
        // RESERVED and never authorizes replay of a possibly transmitted request.
        var probes = trial.Probes();
        var sharedReserved = !RotorPartRules.IsSplit(probes[0].Route.Group);
        for (int i = 1; i < probes.Length; i++)
        {
            var route = probes[i].Route;
            ModelProfileService.DeliveryResponse reply;
            try
            {
                reply = await profiles.SendTrialAsync(id, Station(plan, route), attempt, route.Id, token, i+1, sharedReserved);
            }
            catch (ModelProfileException ex)
            {
                return await HoldPairAsync(result, plan, attempt, trial, $"Discovery could not continue at {route.Group}. {ex.Message}");
            }
            probes[i] = probes[i] with { Reply = reply };
            trial = trial with { SecondReply = probes[1].Reply, Additional = probes.Skip(2).ToArray() };
            var state = ModelProfileService.DeliveryState(reply);
            await TraceReplyAsync(result, plan, route, reply, probes[i].Baseline, "DISCOVERY");
            var priorAccepted = probes.Take(i).Any(p => ModelProfileService.DeliveryState(p.Reply!) == "SENT");
            if (!priorAccepted && state == "WAITING_MES_UNLOCK")
                return await ParkLockedAsync(id, attempt, reply, plan.Wo, result.SerialNumber);
            if (!priorAccepted && state == "MES_FULL")
                return await StopGroupAsync(result, plan, route, attempt, state, reply);
            if (state != "SENT" && (state != "UNVERIFIED" || reply.Status is not (400 or 422)))
                return await HoldPairAsync(result, plan, attempt, trial, $"Uncertain or blocked response from {route.Group}. Review before retrying.");
            sharedReserved |= !RotorPartRules.IsSplit(route.Group);
            if (i < probes.Length-1) await AttemptStateAsync(attempt, "RESERVED", reply.Status, trial.Encode());
        }
        if (!probes.Any(p => ModelProfileService.DeliveryState(p.Reply!) == "SENT"))
        {
            await AttemptStateAsync(attempt, "REJECTED", probes[^1].Reply!.Status, trial.Encode());
            await new RotorQuotaService(db).FinishAsync(plan.Wo, result.SerialNumber, "full");
            return new("NEEDS_REVIEW", "MES rejected every eligible discovery destination.");
        }

        await AttemptStateAsync(attempt, "VERIFYING", 200, trial.Encode());
        return await VerifyPairAsync(result, plan, attempt, trial, token);
    }

    private async Task<Outcome> HoldPairAsync(ProductionResultEvent result, Plan plan, long attempt, PairedTrial trial, string reason)
    {
        await AttemptStateAsync(attempt, "UNKNOWN", null, trial.Encode());
        await TraceAsync(result, plan, null, "REVIEW_REQUIRED", TraceStatus.Failed,
            new { reason = reason.StartsWith("Discovery could not continue") ? "DISCOVERY_INTERRUPTED" : reason });
        return new("UNVERIFIED", reason);
    }

    private async Task<Outcome> VerifyPairAsync(ProductionResultEvent result, Plan plan, long attempt,
        PairedTrial trial, CancellationToken token)
    {
        Dictionary<string, int?> groups;
        try { groups = await ReadYieldAsync(result, token); }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            ex is ModelProfileException or HttpRequestException or OperationCanceledException)
        {
            await TraceAsync(result, plan, null, "YIELD_UNAVAILABLE", TraceStatus.Pending, new { reason = "CHECK_PENDING" });
            return new("VERIFYING_GROUP", $"Waiting for group yield. No resend. {ex.Message}");
        }

        var probes = trial.Probes();
        foreach (var probe in probes)
            await TraceYieldAsync(result, plan, probe.Route, probe.Baseline, groups.GetValueOrDefault(probe.Route.Group));
        if (probes.Any(p => groups.TryGetValue(p.Route.Group, out var n) && (n == null || n < p.Baseline)))
            return await HoldPairAsync(result, plan, attempt, trial, "Missing or decreasing group quantity. Review before retrying.");
        var increased = probes.Where(p => groups.GetValueOrDefault(p.Route.Group) > p.Baseline).ToArray();
        if (increased.Length > 1)
            return await HoldPairAsync(result, plan, attempt, trial, "Multiple candidate groups increased in MES yield. Review possible double counting.");
        var winner = increased.SingleOrDefault()?.Route;
        if (winner == null || trial.Observed != winner.Id)
        {
            if (trial.Observed.HasValue && winner != null)
                return await HoldPairAsync(result, plan, attempt, trial, "Group yield changed during verification.");
            trial = trial with { Observed = winner?.Id };
            var checks = (await db.Database.SqlQuery<int>($"""
                UPDATE mes_wo_attempt SET verification_checks=verification_checks+1,response={trial.Encode()},updated_at=now()
                WHERE id={attempt} AND state=mes_attempt_state_code('VERIFYING')
                RETURNING verification_checks AS "Value"
                """).ToListAsync(token)).Single();
            if (checks >= MaxYieldChecks && winner == null)
                return await HoldPairAsync(result, plan, attempt, trial, $"No yield increase for {string.Join(", ", probes.Select(p => p.Route.Group))}. Review route. No resend.");
            return new("VERIFYING_GROUP", "Waiting for stable group yield. No resend.");
        }
        var reply = increased.Single().Reply;
        if (reply == null || ModelProfileService.DeliveryState(reply) != "SENT")
            return await HoldPairAsync(result, plan, attempt, trial, "Yield increase conflicts with the MES reply.");

        await using (var tx = await db.Database.BeginTransactionAsync(token))
        {
            var tried = probes.Select(p => p.Route.Id).ToArray();
            var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_wo_attempt SET route_id={winner.Id},before_quantity={increased.Single().Baseline},state=mes_attempt_state_code('ACCEPTED'),updated_at=now()
                WHERE id={attempt} AND state=mes_attempt_state_code('VERIFYING')
                """, token);
            if (changed != 1) throw new ModelProfileException("Trial already resolved.", 409);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_wo_route SET verified=(id={winner.Id}), rejected=(id<>{winner.Id})
                WHERE plan_id={plan.Id} AND id=ANY({tried})
                """, token);
            await new RotorQuotaService(db).FinishAsync(plan.Wo, result.SerialNumber, RotorPartRules.IsSplit(winner.Group) ? "full" : "accepted");
            await tx.CommitAsync(token);
        }
        await SaveProfileAsync(result, plan, winner, token);
        return new("SENT", $"Group {winner.Group} confirmed by MES yield.", Destination(plan, winner));
    }
}
