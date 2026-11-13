using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Services;

public sealed class WorkOrderService(RotorMonitorDbContext db, TimeProvider timeProvider)
{
    public static string? Validate(UpsertWorkOrderRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.WorkOrder) ||
            string.IsNullOrWhiteSpace(request.Model) || request.TargetQty < 1)
            return "workOrder, model and targetQty greater than zero are required.";
        return null;
    }

    public async Task<object> UpsertAsync(UpsertWorkOrderRequest request,
        CancellationToken cancellationToken)
    {
        var number = request.WorkOrder.Trim();
        var now = timeProvider.GetUtcNow();
        await using var transaction=await db.Database.BeginTransactionAsync(cancellationToken);
        await ProductionConcurrency.LockWorkOrderAsync(db,number,cancellationToken);
        var workOrder = await db.WorkOrders.SingleOrDefaultAsync(
            x => x.WorkOrderNumber == number, cancellationToken);
        if (workOrder is null)
        {
            workOrder = new WorkOrder
            {
                WorkOrderNumber = number,
                CreatedAt = now,
                Status = "ACTIVE"
            };
            db.WorkOrders.Add(workOrder);
        }

        workOrder.Model = request.Model.Trim();
        workOrder.TargetQty = request.TargetQty;
        workOrder.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ToResponse(workOrder);
    }

    public async Task<object?> GetByNumberAsync(string number, CancellationToken cancellationToken)
    {
        var workOrder = await db.WorkOrders.AsNoTracking().SingleOrDefaultAsync(
            x => x.WorkOrderNumber == number, cancellationToken);
        return workOrder is null ? null : ToResponse(workOrder);
    }

    private static object ToResponse(WorkOrder x) => new
    {
        workOrder = x.WorkOrderNumber,
        x.Model,
        x.TargetQty,
        x.ActualQty,
        x.CurrentPassQty,
        x.CurrentFailQty,
        x.PassAttemptQty,
        x.FailAttemptQty,
        x.Status,
        x.FirstResultAt,
        x.LastResultAt,
        x.CompletedAt,
        x.PurgeAfter
    };
}
