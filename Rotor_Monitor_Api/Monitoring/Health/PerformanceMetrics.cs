using RotorMonitor.Api.Infrastructure.Services;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed class PerformanceMetrics
{
    public ConnectionMetrics Requests { get; } = new();
    public ConnectionMetrics Workers { get; } = new();
    private long _httpRequests;
    private long _httpErrors;
    private long _httpTotalMilliseconds;
    private long _ingestionRequests;
    private long _ingestionRetries;
    private long _ingestionTotalMilliseconds;
    private long _workOrderLockTotalMilliseconds;
    private long _workOrderLockWaits;
    private long _databaseCommands;
    private long _databaseFailures;
    private long _databaseTotalMilliseconds;
    private readonly ConcurrentDictionary<string, long> _statusCodes = new();

    public void RecordHttp(string statusCode, long elapsedMilliseconds)
    {
        Interlocked.Increment(ref _httpRequests);
        Interlocked.Add(ref _httpTotalMilliseconds, elapsedMilliseconds);
        if (statusCode[0] is '4' or '5') Interlocked.Increment(ref _httpErrors);
        _statusCodes.AddOrUpdate(statusCode, 1, static (_, value) => value + 1);
    }

    public void RecordIngestion(long elapsedMilliseconds)
    {
        Interlocked.Increment(ref _ingestionRequests);
        Interlocked.Add(ref _ingestionTotalMilliseconds, elapsedMilliseconds);
    }

    public void RecordIngestionRetry() => Interlocked.Increment(ref _ingestionRetries);
    public void RecordWorkOrderLock(long elapsedMilliseconds)
    {
        Interlocked.Increment(ref _workOrderLockWaits);
        Interlocked.Add(ref _workOrderLockTotalMilliseconds, elapsedMilliseconds);
    }

    public void RecordDatabase(TimeSpan duration, bool failed = false)
    {
        Interlocked.Increment(ref _databaseCommands);
        Interlocked.Add(ref _databaseTotalMilliseconds, (long)duration.TotalMilliseconds);
        if (failed) Interlocked.Increment(ref _databaseFailures);
    }

    public object Snapshot()
    {
        var httpRequests = Interlocked.Read(ref _httpRequests);
        var ingestionRequests = Interlocked.Read(ref _ingestionRequests);
        var databaseCommands = Interlocked.Read(ref _databaseCommands);
        var workOrderLockWaits = Interlocked.Read(ref _workOrderLockWaits);
        return new
        {
            generatedAt = DateTimeOffset.UtcNow,
            http = new
            {
                requests = httpRequests,
                errors = Interlocked.Read(ref _httpErrors),
                averageMilliseconds = Average(_httpTotalMilliseconds, httpRequests),
                statusCodes = _statusCodes.OrderBy(x => x.Key).ToDictionary()
            },
            ingestion = new
            {
                requests = ingestionRequests,
                retries = Interlocked.Read(ref _ingestionRetries),
                averageMilliseconds = Average(_ingestionTotalMilliseconds, ingestionRequests),
                workOrderLockWaits,
                averageWorkOrderLockWaitMilliseconds = Average(_workOrderLockTotalMilliseconds, workOrderLockWaits)
            },
            database = new
            {
                connections = new { requests = Requests.Snapshot(), workers = Workers.Snapshot() },
                commands = databaseCommands,
                failures = Interlocked.Read(ref _databaseFailures),
                averageMilliseconds = Average(_databaseTotalMilliseconds, databaseCommands)
            }
        };
    }

    private static double Average(long total, long count) => count == 0 ? 0 : Math.Round(total / (double)count, 2);
}

public sealed class PerformanceMetricsMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, PerformanceMetrics metrics)
    {
        var started = Stopwatch.GetTimestamp();
        try { await next(context); }
        finally
        {
            metrics.RecordHttp(context.Response.StatusCode.ToString(),
                (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}

public sealed class PerformanceDbCommandInterceptor(PerformanceMetrics metrics) : DbCommandInterceptor
{
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default) => new(result);

    public override ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        metrics.RecordDatabase(eventData.Duration);
        return new(result);
    }

    public override ValueTask<int> NonQueryExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        metrics.RecordDatabase(eventData.Duration);
        return new(result);
    }

    public override ValueTask<object?> ScalarExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, object? result,
        CancellationToken cancellationToken = default)
    {
        metrics.RecordDatabase(eventData.Duration);
        return new(result);
    }

    public override Task CommandFailedAsync(
        DbCommand command, CommandErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        metrics.RecordDatabase(eventData.Duration, true);
        return Task.CompletedTask;
    }
}
