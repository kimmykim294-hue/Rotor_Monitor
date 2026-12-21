using Microsoft.EntityFrameworkCore;
using Npgsql;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Production.Services;

public static class ProductionConcurrency
{
    // All ingestion/archive paths acquire WO first, then machine (when required).
    // Transaction-scoped locks are released on commit, rollback or disconnect.
    public static Task LockWorkOrderAsync(RotorMonitorDbContext db, string workOrder, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(741903, hashtext({workOrder}))", token);

    // Multiple machines producing the same WO may hold this shared lock together.
    // Retention takes LockWorkOrderAsync (exclusive) and therefore cannot archive
    // until every in-flight result for that WO has committed or rolled back.
    public static Task LockActiveWorkOrderSharedAsync(RotorMonitorDbContext db, string workOrder,
        CancellationToken token) => db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock_shared(741903, hashtext({workOrder}))", token);

    // Ingestion never locks a whole work order. Only competing attempts for the
    // same WO/process/serial are serialized; shared aggregates use atomic upserts.
    public static Task LockProductionSerialAsync(RotorMonitorDbContext db, string workOrder,
        string process, string serial, CancellationToken token)
    {
        var key = $"{workOrder}\u001f{process}\u001f{serial}";
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(741904, hashtext({key}))", token);
    }

    public static bool IsRetryable(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is PostgresException postgres && postgres.SqlState is
                PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected)
                return true;
        return false;
    }
}

public sealed class ProductionBusyException(Exception innerException)
    : Exception("Production data is busy. Retry the same eventId shortly.", innerException);

public sealed class ProductionHistoryExpiredException()
    : InvalidOperationException("WO_HISTORY_EXPIRED: This work-order history or process has already passed its retention period.");
