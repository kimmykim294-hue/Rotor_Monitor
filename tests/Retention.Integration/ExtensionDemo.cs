using RotorMonitor.Api.Production.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Validation;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;


internal static class ExtensionDemo
{
    // Only the test database and ingestion service. No MES clients or hosted delivery workers.
    public static async Task RunAsync(string connection, Func<RotorMonitorDbContext, ProductionResultService> ingestion)
    {
        var builder = WebApplication.CreateBuilder(Array.Empty<string>());
        builder.Services.AddDbContext<RotorMonitorDbContext>(o => o.UseNpgsql(connection));
        await using var app = builder.Build();
        ExtensionRequest[] orders = [
            new("SIM-EXT-BAL-01", ProductionProcesses.ActiveBalance, "SIM-BAL-PART", 2, MacAddress: "02AA00000001"),
            new("SIM-EXT-INS-01", ProductionProcesses.AutoInsertMagnetRubber, "SIM-INS-PART", 2, MacAddress: "02AA00000002")
        ];
        foreach (var order in orders)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
            if (order == orders[0]) await db.Database.MigrateAsync();
            var now = DateTimeOffset.UtcNow.AddSeconds(-10);
            var wo = db.WorkOrders.Add(new() { WorkOrderNumber = order.WorkOrder, Model = "SIM-EXT",
                TargetQty = 2, CreatedAt = now, UpdatedAt = now }).Entity;
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO work_order_part_targets(work_order_id,part_no,plan_qty,first_result_at,resolved_at,lookup_status)
                VALUES({wo.Id},{order.PartNo},2,now(),now(),2);
                INSERT INTO work_order_part_catalogs(work_order_id,loaded_at,part_count) VALUES({wo.Id},now(),1)
                """);
            var service = ingestion(db);
            for (var i = 1; i <= 2; i++)
                await service.AcceptAsync(new ProductionResultRequest(Guid.NewGuid(), now.AddSeconds(i),
                    new MachinePayload(order.WorkOrder, "TEST", "TEST", order.MacAddress!),
                    new ProductionPayload(order.WorkOrder, $"{order.WorkOrder}-{i}", order.PartNo, "ROTOR ASSY SIM-EXT"),
                    new ProductionResultPayload("PASS", 10, null, null), order.ProcessType), default);
        }
        app.MapGet("/demo", async (RotorMonitorDbContext db) => await db.Database.SqlQueryRaw<State>("""
            SELECT w."WorkOrderNumber" AS "WorkOrder", p.part_no AS "PartNo", m."MachineId" AS "MachineId",
                p.current_pass_qty AS "Pass", t.plan_qty AS "Target", p.additional_qty AS "AdditionalQty",
                s."Status"=2 AS "Completed"
            FROM work_order_part_progress p JOIN work_orders w ON w."Id"=p.work_order_id
            JOIN work_order_part_targets t USING(work_order_id,part_no)
            JOIN work_order_process_summaries s ON s."WorkOrderRefId"=p.work_order_id AND s."ProcessType"=p.process
            JOIN production_result_events e ON e."WorkOrderRefId"=w."Id"
            JOIN machines m ON m."Id"=e."MachineRefId"
            WHERE e."Disposition"=1 GROUP BY 1,2,3,4,5,6,7 ORDER BY 1
            """).ToListAsync());
        app.MapPost("/work-orders/production-extension", (ExtensionRequest input, RotorMonitorDbContext db, CancellationToken ct) =>
            ProductionExtensionService.ApproveAsync(input, null, db, ct));
        app.MapPost("/production-results", async (ProductionResultRequest input, RotorMonitorDbContext db, CancellationToken ct) =>
        {
            if (!orders.Any(o => o.WorkOrder == input.Production?.WorkOrder && o.PartNo == input.Production?.PartNo
                && o.ProcessType == input.ProcessType)) return Results.BadRequest();
            var error = ProductionResultRequestValidator.Validate(input);
            if (error != null) return Results.BadRequest(error);
            try { return Results.Accepted(value: await ingestion(db).AcceptAsync(input, ct)); }
            catch (Exception ex) when (ex is PartTargetFullException or WorkOrderProcessFullException)
            { return Results.Conflict(new { error = ex.Message }); }
        });
        await app.RunAsync("http://127.0.0.1:5109");
    }

    private sealed record State(string WorkOrder, string PartNo, string MachineId, int Pass, int Target, int AdditionalQty, bool Completed);
}

