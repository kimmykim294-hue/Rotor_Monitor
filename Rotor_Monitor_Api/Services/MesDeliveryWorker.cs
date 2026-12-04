using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Services;

public sealed class MesDeliveryWorker(IServiceScopeFactory scopes, ILogger<MesDeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow;
        var nextDelivery = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(1);
        while (!token.IsCancellationRequested)
        {
            try
            {
                now = DateTimeOffset.UtcNow;
                var preparationBoundary = now.AddSeconds(-30);
                while (!token.IsCancellationRequested &&
                    await DeliverNextAsync(preparationBoundary, token, prepareOnly: true)) { }
                if (DateTimeOffset.UtcNow >= nextDelivery)
                {
                    var boundary = nextDelivery;
                    while (!token.IsCancellationRequested && await DeliverNextAsync(boundary, token)) { }
                    now = DateTimeOffset.UtcNow;
                    nextDelivery = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(1);
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            { logger.LogError(ex, "MES queue processing interrupted"); }
            await Task.Delay(TimeSpan.FromSeconds(5), token);
        }
    }

    private async Task<bool> DeliverNextAsync(DateTimeOffset boundary, CancellationToken token, bool prepareOnly = false)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
        var profiles = scope.ServiceProvider.GetRequiredService<ModelProfileService>();
        long id;
        string? pendingDestination;
        await using (var tx = await db.Database.BeginTransactionAsync(token))
        {
            id = (await db.Database.SqlQuery<long>($"""
                SELECT result_id AS "Value" FROM mes_delivery
                WHERE received_at < {boundary} AND
                    ((state='QUEUED' AND NOT {prepareOnly}) OR (updated_at < {boundary} AND
                        (state IN ('WAITING_PROFILE','SENT_PENDING_PROFILE') OR
                         (state='NEEDS_REVIEW' AND detail='Verify the part destination in Saved Profiles.'))))
                ORDER BY received_at,result_id LIMIT 1 FOR UPDATE SKIP LOCKED
                """).ToListAsync(token)).SingleOrDefault();
            if (id == 0) return false;
            pendingDestination = await db.Database.SqlQuery<string>($"""
                SELECT destination AS "Value" FROM mes_delivery WHERE result_id={id} AND state='SENT_PENDING_PROFILE'
                """).SingleOrDefaultAsync(token);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE mes_delivery SET state='SENDING', attempts=attempts+1, updated_at=now() WHERE result_id={id}", token);
            await tx.CommitAsync(token);
        }
        var state = "UNVERIFIED";
        string? destination = null;
        string? detail = null;
        try
        {
            if (pendingDestination != null)
            {
                state = "SENT_PENDING_PROFILE";
                destination = pendingDestination;
                var sentStation = JsonSerializer.Deserialize<MesTrialStation>(pendingDestination)!;
                await profiles.DiscoverDestinationAsync(id, token, sentStation.Group);
                state = "SENT";
                return true;
            }
            var routes = await (from e in db.ProductionResultEvents
                from r in db.ModelProfileRoutes
                where e.Id == id && r.IsActive && r.ModelProfile!.IsActive && r.ModelProfile.Status == "CONFIRMED" &&
                    r.ModelProfile.ModelName == e.WorkOrderRecord!.Model && r.ModelProfile.ProcessType == e.ProcessType &&
                    e.PartNo != null && r.PartNoCondition == e.PartNo && r.LineName == e.LineName &&
                    r.LineName != null && r.SectionName != null && r.StationName != null
                select new MesTrialStation(r.LineName!, r.SectionName!, r.GroupName, r.StationName!)).Distinct().Take(2).ToArrayAsync(token);
            var trial = false;
            if (routes.Length == 0)
            {
                state = "WAITING_PROFILE";
                var discovered = await profiles.DiscoverDestinationAsync(id, token);
                routes = discovered.Stations;
                trial = discovered.RequiresTrial;
                state = "UNVERIFIED";
            }
            if (!trial && routes.Length != 1) throw new ModelProfileException("Verify the part destination in Saved Profiles.", 409);
            if (prepareOnly && !trial)
            {
                destination = JsonSerializer.Serialize(routes[0]);
                state = "QUEUED";
                detail = "Profile destination verified. Waiting for the hourly MES delivery.";
                return true;
            }
            MesTrialStation? sentStationForProfile = null;
            for (var index = 0; index < routes.Length; index++)
            {
                var station = routes[index];
                destination = JsonSerializer.Serialize(station);
                var reply = await profiles.SendTrialAsync(id, [station], token, tryNextGroup: trial && index > 0);
                detail = $"HTTP {reply.Status}: {reply.Body}";
                state = ModelProfileService.DeliveryState(reply);
                if (state == "SENT") sentStationForProfile = station;
                if (state is "SENT" or "WO_FULL" || reply.Status is null) break;
            }
            if (trial && state == "SENT")
            {
                state = "SENT_PENDING_PROFILE";
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE mes_delivery SET state={state},detail={detail},destination={destination},updated_at=now()
                    WHERE result_id={id}
                    """, CancellationToken.None);
                await profiles.DiscoverDestinationAsync(id, token, sentStationForProfile!.Group);
                state = "SENT";
            }
        }
        catch (ModelProfileException ex)
        {
            if (state is not ("WAITING_PROFILE" or "SENT_PENDING_PROFILE")) state = "NEEDS_REVIEW";
            detail = ex.Message;
        }
        catch (Exception ex) { detail ??= ex.Message; }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery SET state={state},detail={detail},destination={destination},updated_at=now() WHERE result_id={id}
            """, CancellationToken.None);
        }
        return true;
    }
}
