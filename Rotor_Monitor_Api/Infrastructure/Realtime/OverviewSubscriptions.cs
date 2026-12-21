using System.Collections.Concurrent;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Realtime;

// Bounded to two processes x three periods, shared by all viewers on this API.
public sealed class OverviewSubscriptions
{
    private readonly ConcurrentDictionary<string, OverviewScope> viewers = new();
    private readonly ConcurrentDictionary<OverviewScope, OverviewSnapshot> snapshots = new();
    public static string Group(int days, string processType = ProductionProcesses.ActiveBalance) => $"overview:{processType}:{days}";
    public void Add(string connectionId, int days, string processType = ProductionProcesses.ActiveBalance) =>
        viewers[connectionId] = new(days, processType);
    public OverviewScope? Remove(string connectionId) => viewers.TryRemove(connectionId, out var scope) ? scope : null;
    public OverviewScope[] ActiveScopes() => viewers.Values.Distinct().ToArray();
    public int[] ActivePeriods() => ActiveScopes().Select(scope=>scope.Days).Distinct().ToArray();
    public OverviewSnapshot? Latest(int days, string processType = ProductionProcesses.ActiveBalance) =>
        snapshots.TryGetValue(new(days,processType), out var value) &&
        DateTimeOffset.UtcNow - value.GeneratedAt < TimeSpan.FromSeconds(15) ? value : null;
    public void Store(OverviewSnapshot snapshot) => snapshots[new(snapshot.Days,snapshot.ProcessType)] = snapshot;
}

public sealed record OverviewScope(int Days, string ProcessType);
public sealed record OverviewSnapshot(int Days, string Version, DateTimeOffset GeneratedAt, object Data,
    string ProcessType = ProductionProcesses.ActiveBalance);
