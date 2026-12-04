using RotorMonitor.Api.Extensions;
using RotorMonitor.Api.Services;
using RotorMonitor.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace RotorMonitor.Api.Endpoints;

public static class ModelProfileEndpoints
{
    private sealed record DeliveryRow(long Id,string Barcode,string? Part,string Process,string Result,string State,string? Detail,string? Destination);
    private sealed record AttemptRow(int Attempt,string State,string? Detail,string? Destination,DateTimeOffset ChangedAt);
    public static IEndpointRouteBuilder MapModelProfileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/model-profiles").WithTags("Model Profiles");
        group.MapGet("/deliveries/{id:long}/history",async (long id,RotorMonitorDbContext db,CancellationToken token) =>
            Results.Ok(await db.Database.SqlQuery<AttemptRow>($"""
                SELECT attempt AS "Attempt",state AS "State",detail AS "Detail",destination AS "Destination",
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
                state AS "State",detail AS "Detail",destination AS "Destination" FROM mes_delivery
                WHERE wo={workOrder} AND result_id<{cursor} ORDER BY result_id DESC LIMIT 101
                """).ToListAsync(token);
            return Results.Ok(new { parts,items=rows.Take(100),more=rows.Count>100 });
        });
        group.MapPost("/deliveries/{id:long}/retry", async (long id,RotorMonitorDbContext db,CancellationToken token) =>
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE mes_delivery SET state='QUEUED',updated_at=now() WHERE result_id={id} AND state IN ('WAITING_PROFILE','WO_FULL','NEEDS_REVIEW') AND result <> 'NG'",token)==1
                ? Results.Ok() : Results.Conflict()).RequireAuthorization();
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
        group.MapGet("/", async (string? search, string? processType, string? sort, ModelProfileService service, CancellationToken token) =>
            Results.Ok(await service.ListAsync(search, processType, sort, token)));
        group.MapGet("/inventory", async (string? processType, string? sort, bool includeReviewed, ModelProfileService service, CancellationToken token) =>
            Results.Ok(await service.InventoryAsync(processType, sort, includeReviewed, token)));
        group.MapGet("/group-catalog", async (string? processType, string? sort, ModelProfileService service, CancellationToken token) =>
            Results.Ok(await service.GroupCatalogAsync(processType, sort, token)));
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
