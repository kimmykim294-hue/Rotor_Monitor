using Microsoft.EntityFrameworkCore;
using Npgsql;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Services;

public static class ProductionConcurrency
{
    // All ingestion/archive paths acquire WO first, then machine (when required).
    // Transaction-scoped locks are released on commit, rollback or disconnect.
    public static Task LockWorkOrderAsync(RotorMonitorDbContext db, string workOrder, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(741903, hashtext({workOrder}))", token);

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
    : Exception("Production data is busy. Retry the same eventId and sourceLogId shortly.", innerException);

public sealed class SourceLogConflictException()
    : Exception("SOURCE_LOG_CONFLICT: This machine/sourceLogId already belongs to another eventId. Retry using the original eventId; use a new sourceLogId only for a genuinely new test.");

public sealed class ProductionHistoryExpiredException()
    : InvalidOperationException("WO_HISTORY_EXPIRED: This work-order history or process has already passed its retention period.");
