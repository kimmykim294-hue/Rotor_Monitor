using RotorMonitor.Api.Production.Services;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class ModelProfileService
{
    internal async Task<DeliveryResponse> SendTrialAsync(long id, MesTrialStation station,
        long attemptId, long routeId, CancellationToken token, int position = 1, bool reuseQuota = false)
    {
        MesTrialStation[] stations = [station];
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM mes_delivery WHERE result_id={id} AND state IN (7,8,15,16)
                UNION ALL SELECT FROM mes_wo_attempt WHERE result_id={id} AND state=mes_attempt_state_code('ACCEPTED')) AS "Value"
            """).SingleAsync(token))
            throw new ModelProfileException("Delivery already settled or cancelled. No resend.", 409);
        var result = await db.ProductionResultEvents.AsNoTracking().Include(x => x.WorkOrderRecord)
            .Include(x => x.BalanceDetails).SingleOrDefaultAsync(x => x.Id == id, token)
            ?? throw new ModelProfileException("Production result not found.", 404);
        if (result.Result == "NG" || result.Disposition != "PRODUCTION")
            throw new ModelProfileException("This production result is excluded from MES delivery.", 422);
        // Automatic-plan stations are already persisted from either a confirmed profile
        // or the catalog-filtered MES line discovery. Re-reading line info here would
        // defeat the profile-first path and can reject a valid saved route before its
        // required post-send history verification.
        // The no-route API attributes production to the operator on the original event.
        var operatorId = result.OperatorId?.Trim();
        if (string.IsNullOrWhiteSpace(operatorId))
            throw new ModelProfileException("Machine operator ID is missing. No result was sent.", 422);
        var wo = result.WorkOrderRecord!;
        var kind = RotorPartRules.Classify(await RotorPartLookup.EffectiveAsync(db, result, token));
        var sharedTwin = (kind is RotorPartKind.Front or RotorPartKind.Rear) &&
            result.ProcessType == ProductionProcesses.ActiveBalance &&
            stations.Any(x => !RotorPartRules.IsSplit(x.Group));
        var quota = new RotorQuotaService(db);
        var routingData = stations.Select(station =>
        {
            string[] fields = [result.SerialNumber, wo.WorkOrderNumber, wo.Model, station.Line,
                station.Section, station.Group, station.Station, "", result.Result, operatorId, "1"];
            if (fields.Any(field => field.Contains('}')))
                throw new ModelProfileException("A routing field contains the MES delimiter.", 422);
            return string.Join('}', fields);
        }).ToArray();
        var balance = result.BalanceDetails;
        var testData = balance is null ? "" : FormattableString.Invariant(
            $"P1_Mass:{balance.P1Mass};P1_Phase:{balance.P1Phase};P2_Mass:{balance.P2Mass};P2_Phase:{balance.P2Phase};ST_Mass:{balance.StMass};ST_Phase:{balance.StPhase};RPM:{balance.RpmRef};CycleTime:{result.CycleTimeSeconds}");
        var endpoint = configuration["MesArchive:TrialSendUrl"]
            ?? "http://10.204.212.22:5207/api/mes/tdc/typed/no-route";
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { routingData, testData })
        };

        // Recheck the current catalog even for pre-existing plans and manual retries.
        var activeGroups = await ActiveGroupsAsync(result.ProcessType, token);
        if (stations.Any(x => !activeGroups.Contains(x.Group)))
            throw new ModelProfileException("The destination group is not active in the catalog for this process.", 409);
        if (sharedTwin && reuseQuota)
        {
            if (position == 1 || !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM rotor_quota_piece q JOIN mes_wo_attempt a ON a.id={attemptId}
                    WHERE q.wo={wo.WorkOrderNumber} AND q.barcode={result.SerialNumber}
                      AND q.side={(kind == RotorPartKind.Front ? "F" : "R")} AND q.state='unknown'
                      AND a.result_id={id} AND a.state=mes_attempt_state_code('RESERVED')) AS "Value"
                """).SingleAsync(token))
                throw new ModelProfileException("Missing shared reservation for the current trial.", 409);
        }
        else if (sharedTwin)
            await quota.ReserveAsync(wo.WorkOrderNumber, result.SerialNumber, kind, token, result.ExtensionNo.HasValue ? result.PartNo : null);
        await MesDispatchGuard.ClaimAsync(db, id, attemptId, routeId, position, token);
        int? status = null;
        string body;
        try
        {
            await DeliveryLease.ConfirmSendAsync(db, $"mes-delivery:{wo.WorkOrderNumber}:{result.ProcessType}");
            using var response = await clients.CreateClient("MesProductionWrite").SendAsync(request, CancellationToken.None);
            status = (int)response.StatusCode;
            body = await response.Content.ReadAsStringAsync();
        }
        catch (MesPausedException ex)
        {
            if (sharedTwin && !reuseQuota) await quota.FinishAsync(wo.WorkOrderNumber, result.SerialNumber, "full");
            throw new ModelProfileException(ex.Message, 503);
        }
        catch (OperationCanceledException) { body = "MES timed out. Delivery could not be verified."; }
        catch (HttpRequestException) { body = "MES connection failed. Delivery could not be verified."; }
        var outcome = new DeliveryResponse(status, body, IsWorkOrderFull(body));
        if (sharedTwin)
        {
            var state = "unknown";
            if (!reuseQuota && DeliveryState(outcome) is ("MES_FULL" or "MES_CLOSED")) state = "full";
            await quota.FinishAsync(wo.WorkOrderNumber, result.SerialNumber, state);
        }
        return outcome;
    }
}
