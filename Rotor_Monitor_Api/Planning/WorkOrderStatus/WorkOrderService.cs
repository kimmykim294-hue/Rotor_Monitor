using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Planning.Services;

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
        return await ToResponseAsync(workOrder, cancellationToken);
    }

    public async Task<object?> GetByNumberAsync(string number, CancellationToken cancellationToken)
    {
        var workOrder = await db.WorkOrders.AsNoTracking().SingleOrDefaultAsync(
            x => x.WorkOrderNumber == number, cancellationToken);
        return workOrder is null ? null : await ToResponseAsync(workOrder, cancellationToken);
    }

    private async Task<object> ToResponseAsync(WorkOrder x, CancellationToken cancellationToken)
    {
        var totals = await db.WorkOrderProcessSummaries.Include(x => x.WorkOrderRecord).AsNoTracking()
            .Where(summary => summary.WorkOrderRefId == x.Id).GroupBy(_ => 1)
            .Select(group => new { CurrentPassQty = group.Sum(v => v.CurrentPassQty),
                CurrentFailQty = group.Sum(v => v.CurrentFailQty), CurrentTestFailQty = group.Sum(v => v.CurrentTestFailQty),
                PassAttemptQty = group.Sum(v => v.PassAttemptQty), FailAttemptQty = group.Sum(v => v.FailAttemptQty),
                TestFailAttemptQty = group.Sum(v => v.TestFailAttemptQty) }).SingleOrDefaultAsync(cancellationToken);
        return new { workOrder = x.WorkOrderNumber, x.Model, x.TargetQty,
            ActualQty = totals?.CurrentPassQty ?? 0, CurrentPassQty = totals?.CurrentPassQty ?? 0,
            CurrentFailQty = totals?.CurrentFailQty ?? 0, CurrentTestFailQty = totals?.CurrentTestFailQty ?? 0,
            PassAttemptQty = totals?.PassAttemptQty ?? 0, FailAttemptQty = totals?.FailAttemptQty ?? 0,
            TestFailAttemptQty = totals?.TestFailAttemptQty ?? 0, x.Status, x.FirstResultAt, x.LastResultAt,
            x.CompletedAt, x.PurgeAfter };
    }
}
