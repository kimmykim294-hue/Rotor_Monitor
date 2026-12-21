using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Planning.Services;
using RotorMonitor.Api.Production.Services;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Realtime;


// Only a dedicated localhost cluster; never reads application credentials.
var connection = new NpgsqlConnectionStringBuilder
{
    Host = "127.0.0.1", Port = 16459, Username = "rotor_test",
    Database = "process_checks_" + Guid.NewGuid().ToString("N")
};
var services = new ServiceCollection();
services.AddLogging(); services.AddSignalR(); services.AddMemoryCache();
services.AddSingleton(TimeProvider.System);
services.AddSingleton<PerformanceMetrics>();
services.Configure<RetentionOptions>(_ => { });
services.Configure<TimeOptions>(_ => { });
services.Configure<ShiftScheduleOptions>(_ => { });
services.AddDbContext<RotorMonitorDbContext>(o => o.UseNpgsql(connection.ToString()));
services.AddScoped<ShiftResolver>(); services.AddScoped<ProductionResultService>();
services.AddScoped<MachineRegistrationService>(); services.AddScoped<MachineProductionHistoryService>();
services.AddScoped<MachineActivityTimelineService>(); services.AddScoped<ProductionHourlySummaryService>();
services.AddScoped<ProductionIssueService>(); services.AddScoped<WorkOrderAutoProvisionService>();
services.AddScoped<DashboardQueryService>();
services.AddScoped<ExternalWorkOrderClient>(p => new(new HttpClient(), p.GetRequiredService<ILogger<ExternalWorkOrderClient>>()));
await using var provider = services.BuildServiceProvider();
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
var token = timeout.Token;
const string mac = "001122334455", balance = ProductionProcesses.ActiveBalance, insert = ProductionProcesses.AutoInsertMagnetRubber;
var origin = DateTimeOffset.UtcNow.AddHours(-1);
origin = new DateTimeOffset(origin.Ticks / 10 * 10, TimeSpan.Zero);
async Task Db(Func<RotorMonitorDbContext, Task> action)
{
    await using var scope = provider.CreateAsyncScope();
    await action(scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>());
}
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    Console.WriteLine("PASS: " + message);
}
await Db(async db =>
{
    await db.Database.MigrateAsync(token);
    foreach (var wo in new[] { "BAL-WO", "INS-WO" })
        db.WorkOrders.Add(new WorkOrder { WorkOrderNumber = wo, Model = "TEST", TargetQty = 100000, Status = "ACTIVE", CreatedAt = origin, UpdatedAt = origin });
    await db.SaveChangesAsync(token);
});
Console.WriteLine("Isolated database: " + connection.Database);
var migrationConnection = new NpgsqlConnectionStringBuilder(connection.ToString()) { Database = connection.Database + "_migration" };
await using (var legacy = new RotorMonitorDbContext(new DbContextOptionsBuilder<RotorMonitorDbContext>().UseNpgsql(migrationConnection.ToString()).Options))
{
    await legacy.GetService<IMigrator>().MigrateAsync("20261105062005_AddMachineDeviceName", token);
    await legacy.Database.ExecuteSqlRawAsync("""
        INSERT INTO machines ("MachineId", "MachineName", "ProcessType", "DeviceName", "IsActive", "RegistrationSource",
            "FirstSeenAt", "LastSeenAt", "CreatedAt", "UpdatedAt", "CalibrationRequestCount", "AlarmCount", "MaintenanceCount")
        VALUES ('AABBCCDDEEFF', 'LEGACY', 'AUTO_INSERT_MAGNET_RUBBER', 'LEGACY-PC', true, 'HEARTBEAT',
            now(), now(), now(), now(), 7, 9, 2);
        INSERT INTO machine_states ("MachineId", "Status", "CurrentWorkOrder", "LastHeartbeatAt", "UpdatedAt")
        VALUES ('AABBCCDDEEFF', 'RUN', 'LEGACY-WO', now(), now());
        INSERT INTO machine_status_events ("MachineId", "Status", "OccurredAt", "ReceivedAt")
        VALUES ('AABBCCDDEEFF', 'ERROR', now(), now());
        """, token);
    var deploymentSql = await File.ReadAllTextAsync("deployment/update-production-20261111.sql", token);
    await legacy.Database.ExecuteSqlRawAsync(deploymentSql, token);
    var profile = await legacy.MachineProcessStates.SingleAsync(token);
    Check(profile.ProcessType == insert && profile.CurrentWorkOrderRecord!.WorkOrderNumber == "LEGACY-WO" && profile.CalibrationRequestCount == 7 && profile.AlarmCount == 9,
        "migration preserves legacy process, WO and lifetime counters");
    Check((await legacy.MachineStatusEvents.SingleAsync(token)).ProcessType == insert && !await legacy.MachineProcessChanges.AnyAsync(token),
        "migration scopes old events without inventing switch history");
    await legacy.Database.ExecuteSqlRawAsync(deploymentSql, token);
    await legacy.Database.MigrateAsync(token);
    Check(await legacy.MachineProcessStates.CountAsync(token) == 1, "migration rerun is idempotent");
}
async Task Heartbeat(string process, int second, string status = "ONLINE")
{
    await using var scope = provider.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
    var clock = new FixedClock(origin.AddSeconds(second));
    var service = new MachineService(db, new MachineRegistrationService(db, clock),
        provider.GetRequiredService<IHubContext<DashboardHub>>(), clock,
        NullLogger<MachineService>.Instance);
    await service.RecordHeartbeatAsync(new("MC-01", mac, status, ProcessType: process, DeviceName: "TEST-PC"), token);
}
async Task Send(string process, string serial, int second)
{
    await using var scope = provider.CreateAsyncScope();
    var request = new ProductionResultRequest(Guid.NewGuid(), origin.AddSeconds(second),
        new("MC-01", process, "OP-" + process, mac),
        new(process == balance ? "BAL-WO" : "INS-WO", serial, null, null),
        new("PASS", process == balance ? 10 : 20, null, null),
        ProcessType: process);
    await scope.ServiceProvider.GetRequiredService<ProductionResultService>().AcceptAsync(request, token);
}
await Heartbeat(balance, 1);
await Send(balance, "BAL-1", 2);
await Db(db => db.MachineStates.ExecuteUpdateAsync(s => s.SetProperty(x => x.LastHeartbeatAt, origin.AddSeconds(40)), token));
await Heartbeat(insert, 10, "CALCULATE");
await Db(async db => Check((await db.MachineStates.SingleAsync(token)).Status == MachineStatus.Calculate,
    "legacy future result timestamp cannot block new process heartbeat status"));
await Send(insert, "INS-1", 11);
await Send(balance, "BAL-BUFFERED", 3);
await Db(async db =>
{
    Check((await db.Machines.SingleAsync(token)).ProcessType == insert, "buffered Balance result does not change current Insert assignment");
    Check((await db.MachineStates.Include(x => x.CurrentWorkOrderRecord).SingleAsync(token)).CurrentWorkOrderRecord!.WorkOrderNumber == "INS-WO", "buffered result cannot overwrite current WO");
    Check(await db.MachineProcessStates.CountAsync(token) == 2, "one computer has two durable process memberships");
    Check(await db.MachineProcessChanges.CountAsync(token) == 1, "one transition recorded");
});
await Heartbeat(balance, 20, "CALCULATE");
await Heartbeat(insert, 15); // A request that entered the server earlier but acquired its lock later.
await Send(insert, "INS-BUFFERED", 12);
await Db(async db =>
{
    Check((await db.Machines.SingleAsync(token)).ProcessType == balance, "stale heartbeat and old Insert result cannot undo return to Balance");
    Check((await db.MachineStates.SingleAsync(token)).CurrentWorkOrderRefId is null, "switch clears live job until fresh production");
    Check(await db.MachineProcessChanges.CountAsync(token) == 2, "round trip has exactly two transitions");
});
await Send(balance, "BAL-BUFFERED-RETURN", 4);
await Db(async db => Check((await db.MachineStates.SingleAsync(token)).CurrentWorkOrderRefId is null,
    "buffered result from previous Balance assignment cannot restore live job after return"));
await Send(balance, "BAL-FRESH", 21);
await Task.WhenAll(Enumerable.Range(0, 30).Select(i => Heartbeat(insert, 100 + i, "ALARM")));
await Db(async db =>
{
    Check(await db.MachineProcessChanges.CountAsync(token) == 3, "30 concurrent same-process heartbeats create one transition");
    Check(await db.MachineStatusEvents.CountAsync(x => x.ProcessType == insert && x.Status == MachineStatus.Error, token) == 1,
        "concurrent alarm heartbeats count one episode");
});
await Task.WhenAll(Enumerable.Range(0, 30).Select(i => Heartbeat(i % 2 == 0 ? balance : insert, 200 + i)));
await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Send(i % 2 == 0 ? balance : insert, "CONCURRENT-" + i, 300 + i)));
await Db(async db =>
{
    var machine = await db.Machines.SingleAsync(token);
    Check(machine.ProcessType == insert && machine.LastProcessHeartbeatAt == origin.AddSeconds(229), "newest ingress wins across competing processes");
    Check(await db.ProductionResultEvents.CountAsync(token) == 46, "concurrent production retains every result");
    var changes = await db.MachineProcessChanges.OrderBy(x => x.ChangedAt).ToListAsync(token);
    Check(changes.Zip(changes.Skip(1)).All(x => x.First.ProcessType == x.Second.PreviousProcessType && x.First.ChangedAt < x.Second.ChangedAt),
        "transition chain is ordered and continuous");
    Check((await db.MachineStates.Include(x => x.CurrentWorkOrderRecord).SingleAsync(token)).CurrentWorkOrderRecord!.WorkOrderNumber == "INS-WO", "mixed concurrent results preserve Insert live WO");
    foreach (var profile in await db.MachineProcessStates.ToListAsync(token))
        Check(profile.AlarmCount == await db.MachineStatusEvents.CountAsync(x => x.ProcessType == profile.ProcessType && x.Status == MachineStatus.Error, token),
            "profile alarm counter matches durable episodes: " + profile.ProcessType);
    await using var transaction = await db.Database.BeginTransactionAsync(token);
    await new MachineRegistrationService(db, TimeProvider.System).RegisterFromHeartbeatAsync("MC-01", mac, "TEST-PC", null, balance, origin.AddSeconds(500), token);
    await transaction.RollbackAsync(token);
});
await Db(async db => Check((await db.Machines.SingleAsync(token)).ProcessType == insert,
    "rollback restores assignment together with transition audit"));
foreach (var process in new[] { balance, insert })
{
    await using var scope = provider.CreateAsyncScope();
    var dashboard = scope.ServiceProvider.GetRequiredService<DashboardQueryService>();
    var range = new DashboardRangeParameters { ProcessType = process, From = origin, To = DateTimeOffset.UtcNow };
    var result = JsonSerializer.SerializeToElement(await dashboard.GetMachineDashboardAsync(mac, range, token), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    Check(result.GetProperty("summary").GetProperty("production").GetProperty("totalAttempts").GetInt32() == (process == balance ? 24 : 22),
        "dashboard filters attempts for " + process);
    Check(result.GetProperty("summary").GetProperty("machine").GetProperty("currentWorkOrder").GetString() == (process == balance ? "BAL-WO" : "INS-WO"),
        "dashboard uses process-specific WO for " + process);
    var directory = JsonSerializer.SerializeToElement(await dashboard.GetMachinesAsync(new() { ProcessType = process }, token), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    Check(directory.GetProperty("total").GetInt32() == 1, "machine remains discoverable in " + process);
    Check(directory.GetProperty("items")[0].GetProperty("status").GetString() == (process == balance ? "MOVED" : "RUN"), "directory separates moved/live status for " + process);
    var stats = await StatusStatistics.ReadAsync(scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>(), TimeProvider.System, mac, "CALCULATE", 1, token, process);
    Check(stats?.LifetimeCount == 1, "CALCULATE counters are isolated for " + process);
}
Console.WriteLine("All process-switch integration checks passed.");
await Task.WhenAll(Enumerable.Range(0, 30).SelectMany(i => new Task[]
{
    Heartbeat(i % 2 == 0 ? balance : insert, 600 + i, "ALARM"),
    Send(i % 2 == 0 ? balance : insert, "MIXED-" + i, 650 + i)
}));
await Db(async db =>
{
    var current = await db.Machines.SingleAsync(token);
    Check(current.ProcessType == insert && current.LastProcessHeartbeatAt == origin.AddSeconds(629), "simultaneous heartbeat and ingestion preserve newest assignment");
    Check(await db.ProductionResultEvents.CountAsync(token) == 76, "simultaneous heartbeat and ingestion lose no results");
    foreach (var profile in await db.MachineProcessStates.ToListAsync(token))
        Check(profile.AlarmCount == await db.MachineStatusEvents.CountAsync(x => x.ProcessType == profile.ProcessType && x.Status == MachineStatus.Error, token),
            "mixed workload keeps status count/audit atomic for " + profile.ProcessType);
});
Console.WriteLine("All migration and mixed-workload checks passed.");

sealed class FixedClock(DateTimeOffset value) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => value;
}
