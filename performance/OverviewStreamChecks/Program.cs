using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using RotorMonitor.Api.Realtime;

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine($"PASS: {name}");
}

var registry = new OverviewSubscriptions();
Parallel.For(0, 100, i => registry.Add($"client-{i}", 1));
Check(registry.ActivePeriods().SequenceEqual([1]), "100 viewers share one active computation period");
registry.Add("client-0", 7);
registry.Add("client-1", 30);
Check(registry.ActivePeriods().Order().SequenceEqual([1, 7, 30]), "period switch does not create duplicate subscriptions");
Parallel.For(0, 100, i => registry.Remove($"client-{i}"));
Check(registry.ActivePeriods().Length == 0, "no computation periods remain after disconnect/unsubscribe");
Check(registry.Remove("missing") is null, "disconnect cleanup is idempotent");
registry.Add("balance",1,"ACTIVE_BALANCE");registry.Add("insert",1,"AUTO_INSERT_MAGNET_RUBBER");
Check(registry.ActiveScopes().Length==2,"Balance and Insert have independent active overview scopes");
Check(OverviewSubscriptions.Group(1,"ACTIVE_BALANCE")!=OverviewSubscriptions.Group(1,"AUTO_INSERT_MAGNET_RUBBER"),"process broadcasts use separate SignalR groups");
registry.Store(new OverviewSnapshot(1,"insert",DateTimeOffset.UtcNow,new{value=20},"AUTO_INSERT_MAGNET_RUBBER"));
Check(registry.Latest(1,"ACTIVE_BALANCE")==null&&registry.Latest(1,"AUTO_INSERT_MAGNET_RUBBER")?.Version=="insert","Insert snapshot never bootstraps Balance");
var snapshot = new OverviewSnapshot(1, "v1", DateTimeOffset.UtcNow, new { value = 10 });
registry.Store(snapshot);
Check(ReferenceEquals(snapshot, registry.Latest(1)), "all subscribers reuse the same snapshot");
registry.Store(snapshot with { GeneratedAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
Check(registry.Latest(1) is null, "stale snapshots cannot bootstrap new subscribers");
Check(typeof(DashboardHub).IsDefined(typeof(AuthorizeAttribute), true), "hub explicitly requires authentication");
try
{
    await new DashboardHub(registry).SubscribeOverview(999);
    throw new Exception("Invalid period was accepted");
}
catch (HubException)
{
    Console.WriteLine("PASS: unsupported periods are rejected before subscription");
}
