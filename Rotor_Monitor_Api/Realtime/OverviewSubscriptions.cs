using System.Collections.Concurrent;

namespace RotorMonitor.Api.Realtime;

// Single-instance registry: at most three snapshots, regardless of viewer count.
public sealed class OverviewSubscriptions
{
    private readonly ConcurrentDictionary<string, int> viewers = new();
    private readonly ConcurrentDictionary<int, OverviewSnapshot> snapshots = new();
    public static string Group(int days) => $"overview:{days}";
    public void Add(string connectionId, int days) => viewers[connectionId] = days;
    public int? Remove(string connectionId) => viewers.TryRemove(connectionId, out var days) ? days : null;
    public int[] ActivePeriods() => viewers.Values.Distinct().ToArray();
    public OverviewSnapshot? Latest(int days) => snapshots.TryGetValue(days, out var value) &&
        DateTimeOffset.UtcNow - value.GeneratedAt < TimeSpan.FromSeconds(15) ? value : null;
    public void Store(OverviewSnapshot snapshot) => snapshots[snapshot.Days] = snapshot;
}

public sealed record OverviewSnapshot(int Days, string Version, DateTimeOffset GeneratedAt, object Data);
