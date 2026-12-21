using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Production.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Realtime;


// Session-local empty tables only. No production data/schema changes or migrations.
var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__RotorMonitor")
    ?? throw new Exception("Set ConnectionStrings__RotorMonitor to run PostgreSQL integration checks.");
var builder = new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = "pg_temp", Pooling = false };
await using var connection = new NpgsqlConnection(builder.ConnectionString);
await connection.OpenAsync();
await using (var setup = new NpgsqlCommand("""
    CREATE TEMP TABLE machines (LIKE public.machines INCLUDING ALL);
    CREATE TEMP TABLE machine_states (LIKE public.machine_states INCLUDING ALL);
    CREATE TEMP TABLE machine_status_events (LIKE public.machine_status_events INCLUDING ALL);
    ALTER TABLE pg_temp.machines ADD COLUMN IF NOT EXISTS "CalibrationRequestCount" bigint NOT NULL DEFAULT 0;
    ALTER TABLE pg_temp.machines ADD COLUMN IF NOT EXISTS "LastCalibrationRequestedAt" timestamptz;
    ALTER TABLE pg_temp.machines ADD COLUMN IF NOT EXISTS "AlarmCount" bigint NOT NULL DEFAULT 0;
    ALTER TABLE pg_temp.machines ADD COLUMN IF NOT EXISTS "MaintenanceCount" bigint NOT NULL DEFAULT 0;
    ALTER TABLE pg_temp.machines ADD COLUMN IF NOT EXISTS "LastAlarmAt" timestamptz;
    ALTER TABLE pg_temp.machines ADD COLUMN IF NOT EXISTS "LastMaintenanceAt" timestamptz;
    ALTER TABLE pg_temp.machine_states ADD COLUMN IF NOT EXISTS "LastProductionSentAt" timestamptz;
    """, connection)) await setup.ExecuteNonQueryAsync();
var services = new ServiceCollection();
services.AddLogging();
services.AddSignalR();
using var provider = services.BuildServiceProvider();
var hub = provider.GetRequiredService<IHubContext<DashboardHub>>();
var options = new DbContextOptionsBuilder<RotorMonitorDbContext>().UseNpgsql(connection).Options;
var clock = DateTimeOffset.UtcNow.AddMinutes(-10);
var start = new DateTimeOffset(clock.Ticks / 10 * 10, TimeSpan.Zero); // PostgreSQL microsecond precision.
const string first = "AABBCCDDEE01";
const string second = "AABBCCDDEE02";
var checks = 0;
async Task Send(string id, string status, int secondOffset, long expected, string? message = null)
{
    await using var db = new RotorMonitorDbContext(options);
    var request = new HeartbeatRequest(id, id, status, message);
    if (MachineService.Validate(request) is not null) throw new Exception("Validation rejected " + status);
    var serverClock = new FixedClock(start.AddSeconds(secondOffset));
    var service = new MachineService(db, new MachineRegistrationService(db, serverClock), hub,
        serverClock, NullLogger<MachineService>.Instance);
    await service.RecordHeartbeatAsync(request, default);
    var count = await db.Machines.AsNoTracking().Where(x => x.MachineId == id).Select(x => x.CalibrationRequestCount).SingleAsync();
    if (count != expected) throw new Exception($"{id} {status}: expected {expected}, got {count}");
    var machineRefId = await db.Machines.Where(x => x.MachineId == id).Select(x => x.Id).SingleAsync();
    var historyCount = await db.MachineStatusEvents.CountAsync(x => x.MachineRefId == machineRefId && x.Status == MachineStatus.Calculate);
    if (historyCount != expected) throw new Exception("History/count mismatch.");
    checks++;
}
await Send(first, "CALCULATE", 1, 1, "Please calibrate");
await Send(first, "CALCULATE", 1, 1); // Exact retry.
await Send(first, " calculate ", 2, 1, "Updated reason");
await Send(first, "ONLINE", 0, 1); // Stale status cannot end the episode.
await Send(first, "CALCULATE", 3, 1);
await Send(first, "CALCULAT", 3, 1); // Legacy spelling remains the same episode.
await Send(first, "ONLINE", 4, 1);
await Send(first, "CALCULATE", 3, 1); // Stale request cannot start an episode.
await Send(first, "CALCULATE", 5, 2, "Please calibrate again");
await Send(first, "CALCULATE", 200, 2); // Timeout alone does not create a new request.
await Send(first, "MAINTENANCE", 201, 2);
await Send(first, "ALARM", 202, 2, "Other alarm");
await Send(first, "CALCULATE", 203, 3, "Third request");
await Send(second, "ONLINE", 1, 0);
await Send(second, "CALCULATE", 2, 1);
await using (var db = new RotorMonitorDbContext(options))
{
    var machine = await db.Machines.AsNoTracking().SingleAsync(x => x.MachineId == first);
    var machineRefId = await db.Machines.Where(x => x.MachineId == first).Select(x => x.Id).SingleAsync();
    var state = await db.MachineStates.AsNoTracking().SingleAsync(x => x.MachineRefId == machineRefId);
    if (machine.LastCalibrationRequestedAt != start.AddSeconds(203) || state.StatusMessage != "Third request")
        throw new Exception("Latest request timestamp/message mismatch.");
    if (WorkOrderCompletion.IsTargetReachedAlarm("CALCULATE", "Target Reached (Full)"))
        throw new Exception("CALCULATE must not complete a work order.");
}
// Simulate failure during counter persistence: heartbeat must roll back too.
await Send(first, "ONLINE", 204, 3);
await using (var command = new NpgsqlCommand("ALTER TABLE pg_temp.machines ADD CONSTRAINT test_count_limit CHECK (\"CalibrationRequestCount\" <= 3)", connection))
    await command.ExecuteNonQueryAsync();
try
{
    await Send(first, "CALCULATE", 205, 4);
    throw new Exception("Expected injected counter failure.");
}
catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.CheckViolation) { }
await using (var db = new RotorMonitorDbContext(options))
{
    var machineRefId = await db.Machines.Where(x => x.MachineId == first).Select(x => x.Id).SingleAsync();
    var state = await db.MachineStates.AsNoTracking().SingleAsync(x => x.MachineRefId == machineRefId);
    if (state.Status != MachineStatus.Run || state.LastHeartbeatAt != start.AddSeconds(204))
        throw new Exception("Heartbeat was not rolled back with failed counter.");
}
await using (var command = new NpgsqlCommand("ALTER TABLE pg_temp.machines DROP CONSTRAINT test_count_limit", connection))
    await command.ExecuteNonQueryAsync();
await Send(first, "CALCULATE", 205, 4); // Same request after rollback counts exactly once.
Console.WriteLine($"Passed {checks} heartbeat/count checks plus timestamp, message, WO completion and atomic rollback checks. Temporary tables only.");

await Send(first, "ONLINE", 206, 4);
await using (var command = new NpgsqlCommand("ALTER TABLE pg_temp.machine_status_events ADD CONSTRAINT test_history_failure CHECK (\"Message\" <> 'FAIL-HISTORY')", connection))
    await command.ExecuteNonQueryAsync();
try { await Send(first, "CALCULATE", 207, 5, "FAIL-HISTORY"); throw new Exception("Expected history failure."); }
catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.CheckViolation }) { }
await using (var db = new RotorMonitorDbContext(options))
{
    var machineRefId = await db.Machines.Where(x => x.MachineId == first).Select(x => x.Id).SingleAsync();
    if (await db.MachineStatusEvents.CountAsync(x => x.MachineRefId == machineRefId && x.Status == MachineStatus.Calculate) != 4 ||
        await db.Machines.Where(x => x.MachineId == first).Select(x => x.CalibrationRequestCount).SingleAsync() != 4 ||
        await db.MachineStates.Where(x => x.MachineRefId == machineRefId).Select(x => x.Status).SingleAsync() != MachineStatus.Run)
        throw new Exception("History failure must roll back heartbeat and count.");
}
await using (var command = new NpgsqlCommand("ALTER TABLE pg_temp.machine_status_events DROP CONSTRAINT test_history_failure", connection))
    await command.ExecuteNonQueryAsync();
await Send(first, "CALCULATE", 207, 5, "Retry after history failure");
Console.WriteLine("Passed history persistence failure rollback and retry check.");

const string statisticsMachine = "AABBCCDDEE03";
await Send(statisticsMachine, "ONLINE", 1, 0);
await using (var db = new RotorMonitorDbContext(options))
{
    var at = DateTimeOffset.Parse("2026-10-27T05:30:00Z");
    foreach (var timestamp in new[] { "2026-10-26T16:59:59Z", "2026-10-26T17:00:00Z", "2026-10-27T05:00:00Z", "2026-10-27T05:30:00Z" })
        db.MachineStatusEvents.Add(new MachineStatusEvent { MachineRefId = db.Machines.Where(x => x.MachineId == statisticsMachine).Select(x => x.Id).Single(), OccurredAt = DateTimeOffset.Parse(timestamp), ReceivedAt = at });
    await db.SaveChangesAsync();
    var fixedClock = new FixedClock(at);
    foreach (var days in new[] { 1, 7, 30 })
    {
        var result = await CalibrationStatistics.ReadAsync(db, fixedClock, statisticsMachine, days, default);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(result);
        var expected = days == 1 ? 2 : 3; // Exclusive 'to'; Bangkok midnight included.
        if (json.GetProperty("total").GetInt64() != expected) throw new Exception("Statistics period total mismatch.");
        var items = json.GetProperty("items").EnumerateArray().ToArray();
        if (items.Length != (days == 1 ? 13 : days)) throw new Exception("Zero-filled bucket count mismatch.");
        if (items.Sum(x => x.GetProperty("Count").GetInt64()) != expected) throw new Exception("Bucket sum mismatch.");
        if (!items.Any(x => x.GetProperty("Count").GetInt64() == 0)) throw new Exception("Missing zero buckets.");
    }
    if (await CalibrationStatistics.ReadAsync(db, fixedClock, "UNKNOWN", 1, default) is not null)
        throw new Exception("Unknown machine should not return statistics.");
    try { await CalibrationStatistics.ReadAsync(db, fixedClock, statisticsMachine, 365, default); throw new Exception("Invalid range accepted."); }
    catch (ArgumentOutOfRangeException) { }
}
Console.WriteLine("Passed isolated statistics checks: Bangkok midnight, exclusive end, hourly/daily buckets, zero filling, machine isolation, missing machine and invalid range.");

const string episodeMachine = "AABBCCDDEE04";
await Send(episodeMachine, "ALARM", 1, 0, "First alarm");
await Send(episodeMachine, "ERROR", 1, 0, "Duplicate");
await Send(episodeMachine, "ERROR", 2, 0, "Changed message, same episode");
await Send(episodeMachine, "MAINTENANCE", 3, 0, "First maintenance");
await Send(episodeMachine, "ALARM", 2, 0, "Stale alarm");
await Send(episodeMachine, "MAINTENANCE", 4, 0);
await Send(episodeMachine, "ALARM", 5, 0, "Second alarm");
await Send(episodeMachine, "MAINTENANCE", 6, 0, "Second maintenance");
await Send(episodeMachine, "CALCULAT", 7, 1);
await Send(episodeMachine, "CALCULATE", 8, 1);
await using (var db = new RotorMonitorDbContext(options))
{
    foreach (var (status, expected, latest) in new[] { ("ALARM", 2L, 5), ("MAINTENANCE", 2L, 6), ("CALCULATE", 1L, 7) })
    {
        var result = await StatusStatistics.ReadAsync(db, new FixedClock(start.AddSeconds(500)), episodeMachine, status, 30, default);
        if (result is null || result.LifetimeCount != expected || result.Total != expected || result.LatestAt != start.AddSeconds(latest))
            throw new Exception("Episode status isolation/alias/count/latest mismatch: " + status);
    }
    try { await StatusStatistics.ReadAsync(db, TimeProvider.System, episodeMachine, "ONLINE", 1, default); throw new Exception("Unsupported status accepted."); }
    catch (ArgumentException) { }
}
Console.WriteLine("Passed Alarm/Maintenance/CALCULATE independent episodes, aliases, message changes, duplicate and stale heartbeats.");

// Run the actual migration commands against session-local legacy tables, never public tables.
await using (var migrationConnection = new NpgsqlConnection(builder.ConnectionString))
{
    await migrationConnection.OpenAsync();
    await using (var setup = new NpgsqlCommand("""
        CREATE TEMP TABLE machines ("Id" bigint PRIMARY KEY, "CalibrationRequestCount" bigint NOT NULL);
        INSERT INTO machines VALUES (1,17);
        CREATE TEMP TABLE calibration_request_events (
          "Id" bigint CONSTRAINT "PK_calibration_request_events" PRIMARY KEY,
          "MachineId" varchar(100) NOT NULL, "OccurredAt" timestamptz NOT NULL,
          "ReceivedAt" timestamptz NOT NULL, "Message" varchar(1000));
        CREATE UNIQUE INDEX "IX_calibration_request_events_MachineId_OccurredAt"
          ON calibration_request_events ("MachineId", "OccurredAt");
        INSERT INTO calibration_request_events VALUES (41, 'LEGACY', '2026-10-28T01:00:00Z', '2026-10-28T01:00:01Z', 'Keep history');
        """, migrationConnection)) await setup.ExecuteNonQueryAsync();
    await using var db = new RotorMonitorDbContext(new DbContextOptionsBuilder<RotorMonitorDbContext>().UseNpgsql(migrationConnection).Options);
    await using var transaction = await db.Database.BeginTransactionAsync();
    var migration = new Rotor_Monitor_Api.Data.Migrations.UnifyMachineStatusStatistics();
    var commands = db.GetService<IMigrationsSqlGenerator>().Generate(migration.UpOperations);
    foreach (var command in commands)
    {
        await using var sql = new NpgsqlCommand(command.CommandText, migrationConnection);
        await sql.ExecuteNonQueryAsync();
    }
    await using var verify = new NpgsqlCommand("""
        SELECT (SELECT count(*) FROM machine_status_events WHERE "Id"=41 AND "Status"='CALCULATE' AND "Message"='Keep history') = 1
          AND (SELECT "CalibrationRequestCount"=17 AND "AlarmCount"=0 AND "MaintenanceCount"=0 FROM machines WHERE "Id"=1)
        """, migrationConnection);
    if (!Equals(await verify.ExecuteScalarAsync(), true)) throw new Exception("Migration did not preserve legacy history/counts.");
    await transaction.CommitAsync();
}
Console.WriteLine("Passed real migration SQL against temporary legacy tables: history and lifetime count preserved.");

// Buffered production can have an older result time but a newer send time.
await using (var db = new RotorMonitorDbContext(options))
{
    var registration = new MachineRegistrationService(db, TimeProvider.System);
    var firstSend = start.AddSeconds(300);
    await registration.TrackResultStateAsync(first, "WO-OLD", "v1", "OP-A", start.AddSeconds(100), firstSend, default);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();
    await registration.TrackResultStateAsync(first, "WO-NEW", "v2", "OP-B", start.AddSeconds(50), firstSend.AddSeconds(10), default);
    await db.SaveChangesAsync();
    db.ChangeTracker.Clear();
    await registration.TrackResultStateAsync(first, "WO-STALE", "v3", "OP-C", start.AddSeconds(500), firstSend.AddSeconds(5), default);
    await registration.TrackResultStateAsync(first, "WO-TIE", "v4", "OP-D", start.AddSeconds(500), firstSend.AddSeconds(10), default);
    await db.SaveChangesAsync();
    var machineRefId = await db.Machines.Where(x => x.MachineId == first).Select(x => x.Id).SingleAsync();
    var current = await db.MachineStates.AsNoTracking().Include(x => x.CurrentWorkOrderRecord).SingleAsync(x => x.MachineRefId == machineRefId);
    if (current.CurrentWorkOrderRecord?.WorkOrderNumber != "WO-NEW" || current.CurrentOperatorId != "OP-B" ||
        current.ProgramVersion != "v2" || current.LastProductionSentAt != firstSend.AddSeconds(10))
        throw new Exception("Current production was rewound by stale/tied delivery.");
}
Console.WriteLine("Passed current-production ordering: buffered older result, stale delivery and equal send-time tie.");

sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
