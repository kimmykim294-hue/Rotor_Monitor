using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace RotorMonitor.Api.Infrastructure.Services;

// Measures EF connection opens, including pool wait and physical connection setup.
public sealed class ConnectionMetrics : DbConnectionInterceptor
{
    private long opened, closed, failed, milliseconds, slow;
    public object Snapshot() => new
    {
        opened = Interlocked.Read(ref opened),
        active = Math.Max(0, Interlocked.Read(ref opened) - Interlocked.Read(ref closed)),
        failures = Interlocked.Read(ref failed),
        opensOverOneSecond = Interlocked.Read(ref slow),
        averageOpenMs = Math.Round((double)Interlocked.Read(ref milliseconds) / Math.Max(1, Interlocked.Read(ref opened)), 2)
    };
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        Interlocked.Increment(ref opened);
        Interlocked.Add(ref milliseconds, (long)eventData.Duration.TotalMilliseconds);
        if (eventData.Duration >= TimeSpan.FromSeconds(1)) Interlocked.Increment(ref slow);
    }
    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ConnectionOpened(connection, eventData);
        return Task.CompletedTask;
    }
    public override void ConnectionClosed(DbConnection connection, ConnectionEndEventData eventData)
        => Interlocked.Increment(ref closed);
    public override Task ConnectionClosedAsync(DbConnection connection, ConnectionEndEventData eventData)
    {
        ConnectionClosed(connection, eventData);
        return Task.CompletedTask;
    }
    public override void ConnectionFailed(DbConnection connection, ConnectionErrorEventData eventData)
        => Interlocked.Increment(ref failed);
    public override Task ConnectionFailedAsync(DbConnection connection, ConnectionErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ConnectionFailed(connection, eventData);
        return Task.CompletedTask;
    }
}
