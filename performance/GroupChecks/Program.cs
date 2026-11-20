using System.Diagnostics;
using System.Data.Common;
using System.Reflection;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Services;

// Never reads application configuration. Only the disposable local test cluster.
var database = "group_checks_" + Guid.NewGuid().ToString("N");
var connection = $"Host=127.0.0.1;Port=55439;Database={database};Username=group_test";
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
var token = timeout.Token;
var counter = new QueryCounter();
var services = new ServiceCollection().AddLogging().AddDbContext<RotorMonitorDbContext>(o => o.UseNpgsql(connection).AddInterceptors(counter));
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
await db.GetService<IMigrator>().MigrateAsync("20261104114501_AddMesSessionAndProductionSnapshots", token);
Console.WriteLine("Isolated database: " + database);
var clock = new TestClock();
var now = clock.GetUtcNow();
db.WorkOrders.Add(new WorkOrder { WorkOrderNumber = "WO1", Model = "TEST", TargetQty = 1800, CreatedAt = now, UpdatedAt = now });
db.WorkOrderProcessSummaries.Add(new WorkOrderProcessSummary { WorkOrder = "WO1", Status = "ACTIVE", UpdatedAt = now });
// Seed only columns available at the deliberately old migration boundary.
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT INTO machines ("MachineId","MachineName","ProcessType","RegistrationSource","IsActive","FirstSeenAt","LastSeenAt","CreatedAt","UpdatedAt")
    VALUES ('MC1','Machine One','ACTIVE_BALANCE','PRODUCTION_RESULT',true,{now},{now},{now},{now}),
           ('MC2','Machine Two','ACTIVE_BALANCE','PRODUCTION_RESULT',true,{now},{now},{now},{now})
    """, token);
db.MachineStates.Add(new MachineState { MachineId = "MC1", CurrentWorkOrder = "WO1", LastHeartbeatAt = now });
await db.SaveChangesAsync(token);
int attempt = 0;
async Task<ProductionResultEvent> Event(string serial, string group, string machine, string result = "PASS", string disposition = "PRODUCTION")
{
    var e = new ProductionResultEvent { EventId = Guid.NewGuid(), WorkOrder = "WO1", SerialNumber = serial,
        GroupName = group, MachineId = machine, MachineName = machine, AttemptNo = ++attempt,
        Result = result, Disposition = disposition, ResultAt = now, ReceivedAt = now, SentAt = now };
    db.ProductionResultEvents.Add(e); await db.SaveChangesAsync(token); return e;
}
var historical = await Event("S1", " balancing ", "MC1");
await Event("S2", "BALANCING", "MC1");
await db.Database.MigrateAsync(token);
await Event("S1", "BALANCING", "MC2"); // New result wins even when old history is replayed later.
using (var worker = new WorkOrderGroupBackfillWorker(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<WorkOrderGroupBackfillWorker>.Instance))
{
    await worker.StartAsync(token);
    await worker.ExecuteTask!;
}
Check(await db.WorkOrderGroups.CountAsync(token) == 1, "Normalize groups and backfill historical membership");
Check(await db.WorkOrderGroupMachines.Where(x => x.MachineId == "MC1").Select(x => x.PassQty).SingleAsync(token) == 1,
    "Backfill cannot overwrite newer machine attribution");
await db.Database.ExecuteSqlInterpolatedAsync($"SELECT project_work_order_group(e) FROM production_result_events e WHERE e.\"Id\" = {historical.Id}", token);
Check(await db.WorkOrderGroupMachines.SumAsync(x => x.PassQty, token) == 2, "Replaying a projected event is idempotent");
await Event("S1", "BALANCING", "MC2", "FAIL");
Check(await db.WorkOrderGroupMachines.SumAsync(x => x.PassQty, token) == 1, "PASS to FAIL subtracts previous contribution");
await Event("S1", "BALANCING", "MC2");
await Event("S1", "BALANCING", "MC2");
Check(await db.WorkOrderGroupMachines.SumAsync(x => x.PassQty, token) == 2, "Repeated PASS does not count the serial twice");
await Event("S1", "ASSY", "MC2");
await Event("REJECTED", "SHOULD_NOT_APPEAR", "MC1", disposition: "WO_OR_LINE_REJECTED");
Check(await db.WorkOrderGroups.CountAsync(token) == 2, "Rejected events do not create groups; same serial can count once in each group");
await using (var transaction = await db.Database.BeginTransactionAsync(token))
{
    await Event("ROLLBACK", "TEMP", "MC1");
    await transaction.RollbackAsync(token);
}
db.ChangeTracker.Clear();
Check(!await db.WorkOrderGroups.AnyAsync(x => x.GroupName == "TEMP", token), "Projection rolls back with ingestion");

var protection = new EphemeralDataProtectionProvider();
db.MesSessionLeases.Add(new MesSessionLease {
    SessionKeyHash = "TEST", EmployeeId = "TEST", Plant = "TEST", CreatedAt = now, LastUsedAt = now, ExpiresAt = now.AddDays(1),
    ProtectedSession = protection.CreateProtector("RotorMonitor.MesSession.v1").Protect(JsonSerializer.Serialize(new {
        session = new { token = "mes-test", isActive = true, expiresAt = now.AddDays(1) },
        accessToken = "api-test", accessTokenExpiresAt = now.AddDays(1) })) });
await db.SaveChangesAsync(token);
var http = new FakeMes();
var sync = new MesProductionSyncService(db, new MesSessionStore(db, http, protection, clock), http, clock,
    NullLogger<MesProductionSyncService>.Instance, Options.Create(new MesArchiveOptions { ProductionSyncMinutes = 10 }));
await sync.SyncActiveAsync(100, token);
var totals = await WorkOrderGroupQuery.LoadAsync(db, ["WO1"], ProductionProcesses.ActiveBalance, token);
Check(totals["WO1"].ActualQty == 1600 && totals["WO1"].Groups.Length == 2, "MES WO sum = BALANCING 1000 + ASSY 600; ignore MES-only group");
Check(totals["WO1"].Groups.Single(x => x.GroupName == "BALANCING").Machines.Length == 2, "Include historical machines even if no longer assigned to WO");
Check(totals["WO1"].LocalActualQty == 3, "Keep MES quantities separate from local unique PASS totals");
await sync.SyncActiveAsync(100, token);
Check(http.Calls == 1, "Fresh groups do not issue duplicate MES requests");
clock.Advance(); http.Status = HttpStatusCode.ServiceUnavailable;
await sync.SyncActiveAsync(100, token);
totals = await WorkOrderGroupQuery.LoadAsync(db, ["WO1"], ProductionProcesses.ActiveBalance, token);
Check(totals["WO1"].ActualQty == 1600 && totals["WO1"].Groups.All(x => x.MesSyncError != null), "MES outage retains last successful quantities with error status");
clock.Advance(); http.Status = HttpStatusCode.Unauthorized;
await sync.SyncActiveAsync(100, token);
Check(await db.MesSessionLeases.AllAsync(x => x.RevokedAt == null, token), "HTTP 401 must not revoke the MES session");
clock.Advance(); http.ThrowTimeout = true;
await sync.SyncActiveAsync(100, token);
Check((await WorkOrderGroupQuery.LoadAsync(db, ["WO1"], ProductionProcesses.ActiveBalance, token))["WO1"].ActualQty == 1600, "Timeout retains quantities and does not crash sync");
http.ThrowTimeout = false;
clock.Advance(); http.Status = HttpStatusCode.OK; http.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
http.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
var firstSync = sync.SyncActiveAsync(100, token);
await http.Entered.Task.WaitAsync(token);
await using (var secondScope = provider.CreateAsyncScope())
{
    var secondDb = secondScope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
    var second = new MesProductionSyncService(secondDb, new MesSessionStore(secondDb, http, protection, clock), http, clock,
        NullLogger<MesProductionSyncService>.Instance, Options.Create(new MesArchiveOptions()));
    var before = http.Calls;
    Check(await second.SyncActiveAsync(100, token) == 0 && http.Calls == before, "Concurrent worker cannot issue a second MES request");
}
http.Gate.SetResult(); await firstSync; http.Gate = null;
clock.Advance(); http.Status = HttpStatusCode.OK; http.MissingAssy = true;
await sync.SyncActiveAsync(100, token);
Check((await WorkOrderGroupQuery.LoadAsync(db, ["WO1"], ProductionProcesses.ActiveBalance, token))["WO1"].Groups.Single(x => x.GroupName == "ASSY").MesSyncError != null,
    "Missing MES group is not silently zeroed");
await Event("S3", "NEW_GROUP", "MC1");
totals = await WorkOrderGroupQuery.LoadAsync(db, ["WO1"], ProductionProcesses.ActiveBalance, token);
Check(totals["WO1"].ActualQty == null && totals["WO1"].KnownMesQty == 1600, "Incomplete total explicitly pending, never mixed with local data");
var dashboard = new DashboardQueryService(db, new MemoryCache(new MemoryCacheOptions()), clock, Options.Create(new TimeOptions()));
var payload = JsonSerializer.SerializeToElement(await dashboard.GetWorkOrdersAsync(new WorkOrderDashboardQueryParameters(), token), new JsonSerializerOptions(JsonSerializerDefaults.Web));
Check(payload.GetProperty("items")[0].GetProperty("groups").GetArrayLength() == 3, "Actual dashboard endpoint returns nested groups");
using (var ambiguous = JsonDocument.Parse("""{"success":true,"data":[{"mo_NUMBER":"W","group_NAME":"G","pass_QTY":"10"},{"mo_NUMBER":"W","group_NAME":"G","pass_QTY":"20"}]}"""))
{
    var rows = (Dictionary<string, int>)typeof(MesProductionSyncService).GetMethod("Parse", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [ambiguous.RootElement])!;
    Check(rows.Count == 0, "Conflicting MES rows are not silently selected or added");
}

// MES completion must use fresh successful values, preserve deadlines and reject
// failed syncs even when a previously successful MES quantity exceeds the target.
await Event("RETENTION-SAMPLE", "BALANCING", "MC1");
await db.WorkOrders.Where(x => x.WorkOrderNumber == "WO1").ExecuteUpdateAsync(s => s.SetProperty(x => x.TargetQty, 900), token);
await db.WorkOrderProcessSummaries.Where(x => x.WorkOrder == "WO1").ExecuteUpdateAsync(s =>
    s.SetProperty(x => x.Status, "ACTIVE").SetProperty(x => x.CurrentPassQty, 50000), token);
clock.Advance(); http.Status = HttpStatusCode.ServiceUnavailable;
await sync.SyncActiveAsync(100, token);
Check(await db.WorkOrderProcessSummaries.AsNoTracking().Where(x => x.WorkOrder == "WO1").AllAsync(x => x.Status == "ACTIVE", token),
    "Failed MES sync and local quantity above target cannot start retention");
clock.Advance(); http.Status = HttpStatusCode.OK; http.MissingAssy = false;
await sync.SyncActiveAsync(100, token);
var completed = await db.WorkOrderProcessSummaries.AsNoTracking().SingleAsync(x => x.WorkOrder == "WO1", token);
Check(completed.Status == "COMPLETED" && completed.CompletionSource == "MES_TARGET_QUANTITY" &&
    completed.PurgeAfter == completed.CompletedAt!.Value.AddDays(7), "Fresh MES target completion starts seven-day retention");
var originalDue = completed.PurgeAfter;
clock.Advance(); await sync.SyncActiveAsync(100, token);
Check(await db.WorkOrderProcessSummaries.AsNoTracking().Where(x => x.WorkOrder == "WO1").AllAsync(x => x.PurgeAfter == originalDue, token),
    "Repeated MES sync cannot extend retention deadline");

// Synthetic timing: 10k result inserts in one transaction, then repeated page-scoped summary queries.
await db.ProductionResultEvents.Where(x => x.WorkOrder == "WO1" && x.MachineId == "MC1")
    .ExecuteUpdateAsync(s => s.SetProperty(x => x.CycleTimeSeconds, (decimal?)80), token);
await db.ProductionResultEvents.Where(x => x.WorkOrder == "WO1" && x.MachineId == "MC2")
    .ExecuteUpdateAsync(s => s.SetProperty(x => x.CycleTimeSeconds, (decimal?)900), token);
var badCycleId = await db.ProductionResultEvents.Where(x => x.WorkOrder == "WO1" && x.MachineId == "MC1").MinAsync(x => x.Id, token);
await db.ProductionResultEvents.Where(x => x.Id == badCycleId)
    .ExecuteUpdateAsync(s => s.SetProperty(x => x.CycleTimeSeconds, (decimal?)-1000), token);
var cycleTimes = await CurrentWorkOrderCycleTime.ReadAsync(db,
    new Dictionary<string,string?> { ["MC1"]="WO1", ["MC2"]="MISSING-WO" }, ProductionProcesses.ActiveBalance, token);
Check(cycleTimes["MC1"] == 80 && cycleTimes["MC2"] == null,
    "WO cycle average isolates machine and current WO and excludes negative values");
var otherProcessCycles = await CurrentWorkOrderCycleTime.ReadAsync(db,
    new Dictionary<string,string?> { ["MC1"]="WO1" }, ProductionProcesses.AutoInsertMagnetRubber, token);
Check(otherProcessCycles["MC1"] == null, "WO cycle averages cannot leak across processes");
var watch = Stopwatch.StartNew();
await using (var transaction = await db.Database.BeginTransactionAsync(token))
{
    await db.Database.ExecuteSqlRawAsync("""
        INSERT INTO production_result_events
        ("EventId", "SchemaVersion", "ProcessType", "OperationCode", "ResultAt", "SentAt", "ReceivedAt", "MachineId", "MachineName",
         "GroupName", "WorkOrder", "SerialNumber", "AttemptNo", "Result", "Disposition", "JigIdsJson", "Shift")
        SELECT gen_random_uuid(), 1, 'ACTIVE_BALANCE', 'ACTIVE_BALANCE', now(), now(), now(), 'MC1', 'MC1',
         'BALANCING', 'WO1', 'LOAD-' || n, 1, 'PASS', 'PRODUCTION', '[]'::jsonb, 'DAY' FROM generate_series(1,10000) n;
        """, token);
    await transaction.CommitAsync(token);
}
Console.WriteLine($"Synthetic 10,000 event inserts with projection: {watch.ElapsedMilliseconds} ms (test DB, not production capacity).");
var durations = new List<double>();
for (var i = 0; i < 30; i++) { watch.Restart(); await WorkOrderGroupQuery.LoadAsync(db, ["WO1"], ProductionProcesses.ActiveBalance, token); durations.Add(watch.Elapsed.TotalMilliseconds); }
durations.Sort();
Console.WriteLine($"Summary read: median {durations[15]:F1} ms, p95 {durations[28]:F1} ms; 10k raw rows, one WO, three groups.");
counter.Commands.Clear();
await WorkOrderGroupQuery.LoadAsync(db, ["WO1"], ProductionProcesses.ActiveBalance, token);
var count = counter.Commands.Count;
Check(!counter.Commands.Any(x => x.Contains("production_result_events", StringComparison.OrdinalIgnoreCase)), "Page reads never scan production history");
counter.Commands.Clear();
await WorkOrderGroupQuery.LoadAsync(db, Enumerable.Range(1, 10).Select(i => "WO" + i).ToArray(), ProductionProcesses.ActiveBalance, token);
Check(count == 3 && counter.Commands.Count == count, "Group detail queries stay at 3 for one or ten work orders (no per-machine queries)");

// Compare insert overhead in the same isolated database, rolling back baseline data and trigger state.
await using (var baseline = await db.Database.BeginTransactionAsync(token))
{
    await db.Database.ExecuteSqlRawAsync("ALTER TABLE production_result_events DISABLE TRIGGER project_group_after_insert", token);
    watch.Restart();
    await db.Database.ExecuteSqlRawAsync("""
        INSERT INTO production_result_events
        ("EventId", "SchemaVersion", "ProcessType", "OperationCode", "ResultAt", "SentAt", "ReceivedAt", "MachineId", "MachineName",
         "GroupName", "WorkOrder", "SerialNumber", "AttemptNo", "Result", "Disposition", "JigIdsJson", "Shift")
        SELECT gen_random_uuid(), 1, 'ACTIVE_BALANCE', 'ACTIVE_BALANCE', now(), now(), now(), 'MC1', 'MC1',
         'BALANCING', 'WO1', 'BASE-' || n, 1, 'PASS', 'PRODUCTION', '[]'::jsonb, 'DAY' FROM generate_series(1,10000) n;
        """, token);
    Console.WriteLine($"Synthetic baseline 10,000 inserts without projection: {watch.ElapsedMilliseconds} ms (transaction rolled back).");
    await baseline.RollbackAsync(token);
}
Console.WriteLine("All group checks passed. Test DB retained only in the disposable cluster.");

static void Check(bool condition, string label) { if (!condition) throw new Exception(label); Console.WriteLine("PASS: " + label); }
sealed class TestClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance() => now = now.AddMinutes(11);
}
sealed class FakeMes : HttpMessageHandler, IHttpClientFactory
{
    public int Calls { get; private set; }
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
    public bool MissingAssy { get; set; }
    public bool ThrowTimeout { get; set; }
    public TaskCompletionSource? Gate { get; set; }
    public TaskCompletionSource? Entered { get; set; }
    public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new Uri("http://mes.test/") };
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Calls++;
        if (ThrowTimeout) throw new TaskCanceledException("Simulated timeout");
        if (Gate != null) { Entered!.TrySetResult(); await Gate.Task.WaitAsync(token); }
        if (request.Headers.Authorization?.Parameter != "api-test") throw new Exception("Missing bearer");
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        if (body.RootElement.GetProperty("session").GetProperty("token").GetString() != "mes-test") throw new Exception("Missing session");
        var rows = new List<object> { new { mo_NUMBER = "WO1", group_NAME = "BALANCING", pass_QTY = "1000" },
            new { mo_NUMBER = "WO1", group_NAME = "MES_ONLY", pass_QTY = "9999" } };
        if (!MissingAssy) rows.Add(new { mo_NUMBER = "WO1", group_NAME = "ASSY", pass_QTY = "600" });
        return new HttpResponseMessage(Status) { Content = new StringContent(JsonSerializer.Serialize(new { success = true, data = rows })) };
    }
}

sealed class QueryCounter : DbCommandInterceptor
{
    public List<string> Commands { get; } = [];
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    { Commands.Add(command.CommandText); return ValueTask.FromResult(result); }
}
