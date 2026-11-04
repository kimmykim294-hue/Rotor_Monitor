using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Services;

public sealed class WorkOrderAutoProvisionService(
    RotorMonitorDbContext db,
    ExternalWorkOrderClient externalClient,
    TimeProvider timeProvider)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ProvisionLocks = new();

    public async Task EnsureExistsAsync(string workOrderNumber, CancellationToken cancellationToken)
    {
        if (await db.WorkOrders.AsNoTracking().AnyAsync(
            x => x.WorkOrderNumber == workOrderNumber, cancellationToken))
            return;

        var provisionLock = ProvisionLocks.GetOrAdd(workOrderNumber, _ => new SemaphoreSlim(1, 1));
        await provisionLock.WaitAsync(cancellationToken);
        try
        {
            if (await db.WorkOrders.AsNoTracking().AnyAsync(
                x => x.WorkOrderNumber == workOrderNumber, cancellationToken))
                return;

            var detail = await externalClient.GetDetailAsync(workOrderNumber, cancellationToken);
            var now = timeProvider.GetUtcNow();
            var entity = new WorkOrder
            {
                WorkOrderNumber = detail.WorkOrderNumber,
                Model = detail.Model,
                TargetQty = detail.TargetQty,
                Status = "ACTIVE",
                CreatedAt = now,
                UpdatedAt = now
            };
            db.WorkOrders.Add(entity);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception)
                when (exception.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.Entry(entity).State = EntityState.Detached;
                if (!await db.WorkOrders.AsNoTracking().AnyAsync(
                    x => x.WorkOrderNumber == workOrderNumber, cancellationToken))
                    throw;
            }
        }
        finally
        {
            provisionLock.Release();
            ProvisionLocks.TryRemove(
                new KeyValuePair<string, SemaphoreSlim>(workOrderNumber, provisionLock));
        }
    }
}
