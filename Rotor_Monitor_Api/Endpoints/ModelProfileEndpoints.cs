using RotorMonitor.Api.MES.Services;
using RotorMonitor.Api.Extensions;

using RotorMonitor.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace RotorMonitor.Api.Endpoints;

public static class ModelProfileEndpoints
{
    private sealed record DeliveryRow(long Id,string Barcode,string? Part,string Process,string Result,string State,string? Detail,string? Destination);
    private sealed record AttemptRow(int Attempt,string State,string? Detail,string? Destination,DateTimeOffset ChangedAt);
    private sealed record PlanRouteRow(string Group, string Section, string Station, int Ordinal, bool Verified, bool Rejected, long Sent, long Reserved);
    public static IEndpointRouteBuilder MapModelProfileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/model-profiles").WithTags("Model Profiles");
        group.MapGet("/deliveries/{id:long}/recovery", async (long id, RotorMonitorDbContext db,
            ModelProfileService profiles, CancellationToken token) =>
        {
            try { return Results.Ok(await new RouteRecoveryService(db, profiles).PreviewAsync(id, token)); }
            catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
        }).RequireAuthorization();
        group.MapPost("/deliveries/{id:long}/recovery/recheck", async (long id, RouteRecoveryService.RecheckRequest input,
            RotorMonitorDbContext db, ModelProfileService profiles, CancellationToken token) =>
        {
            try { return Results.Ok(await new RouteRecoveryService(db, profiles).RecheckAsync(id, input, token)); }
            catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
        }).RequireAuthorization().WithRequestTimeout("batch");
        group.MapPost("/deliveries/{id:long}/recovery", async (long id, RouteRecoveryService.Request input,
            HttpContext context, RotorMonitorDbContext db, ModelProfileService profiles, CancellationToken token) =>
        {
            try { return Results.Ok(await new RouteRecoveryService(db, profiles).RunAsync(id, input,
                UserIdentity.Actor(context.User) ?? "unknown", token)); }
            catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
        }).RequireAuthorization().WithRequestTimeout("batch");
        group.MapGet("/deliveries/{id:long}/plan", async (long id, RotorMonitorDbContext db, CancellationToken token) =>
        {
            var result = await db.ProductionResultEvents.AsNoTracking().Where(x => x.Id == id)
                .Select(x => new { Wo = x.WorkOrderRecord!.WorkOrderNumber, x.WorkOrderRefId, x.ProcessType, x.PartNo, x.LineName }).SingleOrDefaultAsync(token);
            if (result == null) return Results.NotFound();
            var plan = await db.Database.SqlQuery<WorkOrderDeliveryPlanService.Plan>($"""
                SELECT id AS "Id",{result.Wo}::text AS "Wo",{result.ProcessType}::text AS "Process",part AS "Part",line AS "Line",part_target AS "PartTarget",wo_target AS "WoTarget"
                FROM mes_wo_plan WHERE work_order_id={result.WorkOrderRefId} AND process={ProductionProcessValueConverter.ToCode(result.ProcessType)} AND part={result.PartNo} AND line={result.LineName}
                """).SingleOrDefaultAsync(token);
            if (plan == null) return Results.Ok(new { plan = (object?)null, routes = Array.Empty<object>() });
            var routes = await db.Database.SqlQuery<PlanRouteRow>($"""
                SELECT r.group_name AS "Group",r.section AS "Section",r.station AS "Station",r.ordinal AS "Ordinal",
                    r.verified AS "Verified",r.rejected AS "Rejected",
                    count(a.id) FILTER(WHERE a.state=mes_attempt_state_code('ACCEPTED')) AS "Sent",
                    count(a.id) FILTER(WHERE a.state IN (mes_attempt_state_code('RESERVED'),mes_attempt_state_code('VERIFYING'),mes_attempt_state_code('UNKNOWN'))) AS "Reserved"
                FROM mes_wo_route r LEFT JOIN mes_wo_attempt a ON a.route_id=r.id
                WHERE r.plan_id={plan.Id} GROUP BY r.id ORDER BY r.ordinal,r.id
                """).ToArrayAsync(token);
            return Results.Ok(new { plan, routes });
        });
        group.MapGet("/deliveries/{id:long}/history",async (long id,RotorMonitorDbContext db,CancellationToken token) =>
            Results.Ok(await db.Database.SqlQuery<AttemptRow>($"""
                SELECT attempt AS "Attempt",mes_delivery_state_name(state) AS "State",detail AS "Detail",destination::text AS "Destination",
                changed_at AS "ChangedAt" FROM mes_delivery_history WHERE result_id={id} ORDER BY id DESC
                """).ToListAsync(token)));
        group.MapGet("/part-targets", async (string workOrder,
            [Microsoft.AspNetCore.Mvc.FromQuery(Name = "partNo")] string[] partNos,
            HttpContext context, ModelProfileService service, CancellationToken token) =>
        {
            if (partNos.Length == 0 || partNos.All(string.IsNullOrWhiteSpace))
                return Results.Problem("The request did not include a partNo.", statusCode: 400);
            var authorization = context.User.Identity?.IsAuthenticated == true &&
                System.Net.Http.Headers.AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var header) &&
                string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ? header : null;
            try { return Results.Ok(await service.PartTargetsAsync(workOrder, partNos, token, authorization)); }
            catch (ModelProfileException ex) { return Results.Problem(ex.Message,statusCode:ex.StatusCode); }
        });
        group.MapGet("/deliveries", async (string workOrder, long? before, RotorMonitorDbContext db,CancellationToken token) =>
        {
            var parts = await db.ProductionResultEvents.AsNoTracking().Where(e=>e.WorkOrderRecord!.WorkOrderNumber==workOrder)
                .GroupBy(e=>new {e.PartNo,e.ProcessType}).Select(g=>new {g.Key.PartNo,g.Key.ProcessType, received=g.Count()}).ToListAsync(token);
            var cursor = before ?? long.MaxValue;
            var rows = await db.Database.SqlQuery<DeliveryRow>($"""
                SELECT result_id AS "Id",barcode AS "Barcode",part AS "Part",process AS "Process",result AS "Result",
                state AS "State",detail AS "Detail",destination AS "Destination" FROM mes_delivery_read
                WHERE wo={workOrder} AND result_id<{cursor} ORDER BY result_id DESC LIMIT 101
                """).ToListAsync(token);
            return Results.Ok(new { parts,items=rows.Take(100),more=rows.Count>100 });
        });
        group.MapPost("/deliveries/{id:long}/retry", async (long id,RotorMonitorDbContext db,CancellationToken token) =>
            await WorkOrderDeliveryPlanService.QueueRetryAsync(db, id, token)
                ? Results.NoContent() : Results.Conflict(new { error = "This delivery is no longer eligible for retry. Refresh to see its current status." })).RequireAuthorization();
        group.MapGet("/{id:long}", async (long id, ModelProfileService service, CancellationToken token) =>
            await service.DetailAsync(id, token) is { } profile ? Results.Ok(profile) : Results.NotFound());
        group.MapGet("/rotor-history", async (string workOrder, ModelProfileService service, CancellationToken token) =>
        {
            try { return Results.Ok(await service.ReadRotorHistoryAsync(workOrder.Trim(), token)); }
            catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
        }).RequireAuthorization();
        group.MapGet("/{id:long}/parts", async (long id, string workOrder, ModelProfileService service, CancellationToken token) =>
        {
            try { return Results.Ok(await service.ProfilePartsAsync(id, workOrder, token)); }
            catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
        });
        group.MapPut("/{id:long}/parts/{resultId:long}", async (long id, long resultId, MesTrialStation station,
            ModelProfileService service, CancellationToken token) =>
        {
            try { return Results.Ok(await service.SavePartStationAsync(id,resultId,station,token)); }
            catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
        }).RequireAuthorization();
        group.MapPost("/verified-rotor-history", async (VerifiedRotorHistory input, HttpContext context,
            ModelProfileService service, CancellationToken token) =>
        {
            try
            {
                await service.InitializeRotorHistoryAsync(input, UserIdentity.Actor(context.User) ?? "unknown", token);
                return Results.NoContent();
            }
            catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
        }).RequireAuthorization();
        group.MapGet("/trial-results", async (string workOrder, string? processType, ModelProfileService service, CancellationToken token) =>
            Results.Ok(await service.TrialResultsAsync(workOrder, processType, token)));
        group.MapGet("/trial-stations/{id:long}", async (long id, bool? configuring, ModelProfileService service, CancellationToken token) =>
        {
            try { return Results.Ok(await service.TrialStationsAsync(id, token, configuring == true)); }
            catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
        });
        group.MapPost("/trial-send/{id:long}", async (long id, MesTrialStation[] stations, ModelProfileService service, CancellationToken token) =>
        {
            try { return Results.Ok(await service.SendManualAsync(id, stations, token)); }
            catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); }
        }).RequireAuthorization();
        group.MapGet("/", async (string? search, string? processType, string? sort, int? page, int? pageSize,
            ModelProfileService service, CancellationToken token) =>
        {
            var requestedPage = page ?? 1; var requestedSize = pageSize ?? 10;
            if (requestedPage < 1 || requestedSize is < 1 or > 100)
                return Results.BadRequest(new { error = "page must be at least 1 and pageSize must be between 1 and 100." });
            return Results.Ok(await service.ListAsync(search, processType, sort, requestedPage, requestedSize, token));
        });
        group.MapGet("/inventory", async (string? processType, string? sort, bool includeReviewed,
            int? page, int? pageSize, ModelProfileService service, CancellationToken token) =>
        {
            var requestedPage = page ?? 1;
            var requestedSize = pageSize ?? 10;
            if (requestedPage < 1) return Results.BadRequest(new { error = "page must be at least 1." });
            if (requestedSize is < 1 or > 100) return Results.BadRequest(new { error = "pageSize must be between 1 and 100." });
            return Results.Ok(await service.InventoryAsync(processType, sort, includeReviewed,
                requestedPage, requestedSize, token));
        });
        group.MapGet("/group-catalog", async (string? processType, string? sort, int? page, int? pageSize,
            ModelProfileService service, CancellationToken token) =>
        {
            var requestedPage = page ?? 1; var requestedSize = pageSize ?? 10;
            if (requestedPage < 1 || requestedSize is < 1 or > 100)
                return Results.BadRequest(new { error = "page must be at least 1 and pageSize must be between 1 and 100." });
            return Results.Ok(await service.GroupCatalogAsync(processType, sort, requestedPage, requestedSize, token));
        });
        group.MapPut("/group-catalog/{groupName}", Run(async (HttpContext context, string groupName, UpdateMesGroupRequest input, ModelProfileService service, CancellationToken token) =>
            Results.Ok(await service.UpdateGroupCatalogAsync(groupName, input, UserIdentity.Actor(context.User) ?? "unknown", token))));
        group.MapPost("/discover", Run(async (HttpContext context, DiscoverModelProfileRequest input, ModelProfileService service, CancellationToken token) =>
            Results.Ok(await service.DiscoverAsync(input.WorkOrder, input.ProcessType, token))));
        group.MapPost("/", Run(async (HttpContext context, SaveModelProfileRequest input, ModelProfileService service, CancellationToken token) =>
            Results.Ok(await service.CreateAsync(input, UserIdentity.Actor(context.User) ?? "unknown", token))));
        group.MapPost("/import-existing", Run(async (HttpContext context, ImportExistingProfilesRequest input, ModelProfileService service, CancellationToken token) =>
            Results.Ok(await service.ImportExistingAsync(input.ModelName, input.ProcessType, UserIdentity.Actor(context.User) ?? "unknown", token))));
        group.MapPost("/confirm-discovered", Run(async (HttpContext context, ConfirmDiscoveredProfileRequest input, ModelProfileService service, CancellationToken token) =>
            Results.Ok(await service.ConfirmDiscoveredAsync(input, UserIdentity.Actor(context.User) ?? "unknown", token))));
        group.MapPut("/{id:long}", Run(async (HttpContext context, long id, SaveModelProfileRequest input, ModelProfileService service, CancellationToken token) =>
            Results.Ok(await service.UpdateAsync(id, input, UserIdentity.Actor(context.User) ?? "unknown", token))));
        group.MapPost("/{id:long}/confirm", Run(async (HttpContext context, long id, ModelProfileService service, CancellationToken token) =>
            Results.Ok(await service.SetStatusAsync(id, "CONFIRMED", UserIdentity.Actor(context.User) ?? "unknown", token))));
        group.MapPost("/{id:long}/deactivate", Run(async (HttpContext context, long id, ModelProfileService service, CancellationToken token) =>
            Results.Ok(await service.SetStatusAsync(id, "INACTIVE", UserIdentity.Actor(context.User) ?? "unknown", token))));
        return endpoints;
    }

    private static Delegate Run(Func<HttpContext, DiscoverModelProfileRequest, ModelProfileService, CancellationToken, Task<IResult>> action) =>
        async (HttpContext context, DiscoverModelProfileRequest input, ModelProfileService service, CancellationToken token) =>
        { try { return await action(context, input, service, token); } catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); } };
    private static Delegate Run(Func<HttpContext, SaveModelProfileRequest, ModelProfileService, CancellationToken, Task<IResult>> action) =>
        async (HttpContext context, SaveModelProfileRequest input, ModelProfileService service, CancellationToken token) =>
        { try { return await action(context, input, service, token); } catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); } };
    private static Delegate Run(Func<HttpContext, ImportExistingProfilesRequest, ModelProfileService, CancellationToken, Task<IResult>> action) =>
        async (HttpContext context, ImportExistingProfilesRequest input, ModelProfileService service, CancellationToken token) =>
        { try { return await action(context, input, service, token); } catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); } };
    private static Delegate Run(Func<HttpContext, ConfirmDiscoveredProfileRequest, ModelProfileService, CancellationToken, Task<IResult>> action) =>
        async (HttpContext context, ConfirmDiscoveredProfileRequest input, ModelProfileService service, CancellationToken token) =>
        { try { return await action(context, input, service, token); } catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); } };
    private static Delegate Run(Func<HttpContext, long, SaveModelProfileRequest, ModelProfileService, CancellationToken, Task<IResult>> action) =>
        async (HttpContext context, long id, SaveModelProfileRequest input, ModelProfileService service, CancellationToken token) =>
        { try { return await action(context, id, input, service, token); } catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); } };
    private static Delegate Run(Func<HttpContext, long, ModelProfileService, CancellationToken, Task<IResult>> action) =>
        async (HttpContext context, long id, ModelProfileService service, CancellationToken token) =>
        { try { return await action(context, id, service, token); } catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); } };
    private static Delegate Run(Func<HttpContext, string, UpdateMesGroupRequest, ModelProfileService, CancellationToken, Task<IResult>> action) =>
        async (HttpContext context, string groupName, UpdateMesGroupRequest input, ModelProfileService service, CancellationToken token) =>
        { try { return await action(context, groupName, input, service, token); } catch (ModelProfileException ex) { return Results.Problem(ex.Message, statusCode: ex.StatusCode); } };
}
