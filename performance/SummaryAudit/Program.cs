using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Services;

var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__RotorMonitor");
if (string.IsNullOrWhiteSpace(connectionString))
{
    var settingsPath = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "../../../../../Rotor_Monitor_Api/appsettings.json"));
    using var settings = JsonDocument.Parse(File.ReadAllText(settingsPath));
    connectionString = settings.RootElement.GetProperty("ConnectionStrings")
        .GetProperty("RotorMonitor").GetString();
}

await using var connection = new NpgsqlConnection(connectionString);
await connection.OpenAsync();
await using var transaction = await connection.BeginTransactionAsync(
    System.Data.IsolationLevel.RepeatableRead);
await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction))
    await readOnly.ExecuteNonQueryAsync();

if (args.Contains("--output-ranking-only"))
{
    var dbOptions = new DbContextOptionsBuilder<RotorMonitorDbContext>().UseNpgsql(connection).Options;
    await using var db = new RotorMonitorDbContext(dbOptions);
    await db.Database.UseTransactionAsync(transaction);
    using var cache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
    var clock = new RankingClock(DateTimeOffset.UtcNow);
    var dashboard = new DashboardQueryService(db, cache, clock, Options.Create(new TimeOptions()));
    foreach (var process in new[] { "ACTIVE_BALANCE", "AUTO_INSERT_MAGNET_RUBBER" })
    foreach (var days in new[] { 1, 7, 30 })
    {
        var to = clock.GetUtcNow();
        var from = new DateTimeOffset(to.ToOffset(TimeSpan.FromHours(7)).Date, TimeSpan.FromHours(7)).ToUniversalTime().AddDays(1 - days);
        var response = JsonSerializer.SerializeToElement(await dashboard.GetOverviewAsync(default, days, process), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await using var command = new NpgsqlCommand("""
            SELECT machine, sum(output)::bigint AS output FROM (
              SELECT "MachineId" AS machine, "Output" AS output FROM production_hourly_summaries
              WHERE "ProcessType" = @process AND "BucketStart" >= @from AND "BucketStart" <= @to
              UNION ALL
              SELECT "MachineId", "Output" FROM production_daily_summaries
              WHERE "ProcessType" = @process AND "ProductionDate" >= (@from AT TIME ZONE 'Asia/Bangkok')::date
                AND "ProductionDate" <= (@to AT TIME ZONE 'Asia/Bangkok')::date
            ) all_output GROUP BY machine HAVING sum(output) > 0
            ORDER BY output DESC, machine LIMIT 5
            """, connection, transaction);
        command.Parameters.AddWithValue("process", process);
        command.Parameters.AddWithValue("from", from);
        command.Parameters.AddWithValue("to", to);
        var expected = new List<(string, long)>();
        await using (var reader = await command.ExecuteReaderAsync())
            while (await reader.ReadAsync()) expected.Add((reader.GetString(0), reader.GetInt64(1)));
        var actual = response.GetProperty("topOutputMachines").EnumerateArray()
            .Select(x => (x.GetProperty("machineId").GetString()!, x.GetProperty("output").GetInt64())).ToList();
        if (!expected.SequenceEqual(actual)) throw new Exception($"Ranking mismatch: {process}/{days}");
        Console.WriteLine($"PASS: {process}, {days} days: API top five matches independent SQL ({actual.Count} machines)");
    }
    await transaction.RollbackAsync();
    return 0;
}

var checks = new (string Name, string Sql)[]
{
    ("single-scan machine status buckets vs legacy definitions", """
        WITH process_types(process_type) AS (
            VALUES ('ACTIVE_BALANCE'), ('AUTO_INSERT_MAGNET_RUBBER')
        ), legacy AS (
            SELECT p.process_type,
                (SELECT count(*) FROM machine_states s JOIN machines m ON m."MachineId" = s."MachineId"
                 WHERE m."ProcessType" = p.process_type AND s."LastHeartbeatAt" >= now() - interval '2 minutes'
                   AND s."Status" IN ('RUN', 'RUNNING', 'ONLINE')) AS online,
                (SELECT count(*) FROM machine_states s JOIN machines m ON m."MachineId" = s."MachineId"
                 WHERE m."ProcessType" = p.process_type AND s."LastHeartbeatAt" >= now() - interval '2 minutes'
                   AND s."Status" IN ('ERROR', 'ALARM')) AS alarm,
                (SELECT count(*) FROM machine_states s JOIN machines m ON m."MachineId" = s."MachineId"
                 WHERE m."ProcessType" = p.process_type AND s."LastHeartbeatAt" >= now() - interval '2 minutes'
                   AND s."Status" = 'MAINTENANCE') AS maintenance,
                (SELECT count(*) FROM machine_states s JOIN machines m ON m."MachineId" = s."MachineId"
                 WHERE m."ProcessType" = p.process_type AND s."LastHeartbeatAt" >= now() - interval '2 minutes'
                   AND s."Status" IN ('CALCULATE', 'CALCULAT')) AS calculate,
                (SELECT count(*) FROM machine_states s JOIN machines m ON m."MachineId" = s."MachineId"
                 WHERE m."ProcessType" = p.process_type AND s."LastHeartbeatAt" >= now() - interval '2 minutes'
                   AND s."Status" IN ('STANDBY', 'IDLE')) AS idle
            FROM process_types p
        ), single_scan AS (
            SELECT p.process_type,
                count(*) FILTER (WHERE s."Status" IN ('RUN', 'RUNNING', 'ONLINE')) AS online,
                count(*) FILTER (WHERE s."Status" IN ('ERROR', 'ALARM')) AS alarm,
                count(*) FILTER (WHERE s."Status" = 'MAINTENANCE') AS maintenance,
                count(*) FILTER (WHERE s."Status" IN ('CALCULATE', 'CALCULAT')) AS calculate,
                count(*) FILTER (WHERE s."Status" IN ('STANDBY', 'IDLE')) AS idle
            FROM process_types p
            LEFT JOIN machines m ON m."ProcessType" = p.process_type
            LEFT JOIN machine_states s ON s."MachineId" = m."MachineId"
                AND s."LastHeartbeatAt" >= now() - interval '2 minutes'
            GROUP BY p.process_type
        )
        SELECT count(*) FROM legacy l JOIN single_scan n USING (process_type)
        WHERE (l.online, l.alarm, l.maintenance, l.calculate, l.idle)
              IS DISTINCT FROM (n.online, n.alarm, n.maintenance, n.calculate, n.idle)
        """),
    ("raw events vs hourly attempts and measurements", """
        WITH expected AS (
            SELECT date_trunc('hour', "ResultAt" AT TIME ZONE 'Asia/Bangkok') AT TIME ZONE 'Asia/Bangkok' AS bucket,
                   "MachineId" AS machine, "WorkOrder" AS wo,
                   count(*) FILTER (WHERE "Result" = 'PASS') AS pass,
                   count(*) FILTER (WHERE "Result" = 'FAIL') AS fail,
                   coalesce(sum("CycleTimeSeconds") FILTER (WHERE "CycleTimeSeconds" >= 0), 0) AS cycle_total,
                   count(*) FILTER (WHERE "CycleTimeSeconds" >= 0) AS cycle_samples,
                   e."ProcessType" AS process_type, e."OperationCode" AS operation_code,
                   coalesce(sum(d."RPM_Ref"), 0) AS rpm_total,
                   count(d."RPM_Ref") AS rpm_samples
            FROM production_result_events e
            LEFT JOIN balance_result_details d ON d."ProductionResultEventId" = e."Id"
            WHERE e."Disposition" = 'PRODUCTION'
            GROUP BY bucket, machine, wo, process_type, operation_code
        ), actual AS (
            SELECT "BucketStart" AS bucket, "MachineId" AS machine, "WorkOrder" AS wo,
                   "PassAttempts" AS pass, "FailAttempts" AS fail,
                   "CycleTimeTotalSeconds" AS cycle_total, "CycleTimeSamples" AS cycle_samples,
                   "ProcessType" AS process_type, "OperationCode" AS operation_code,
                   "RpmTotal" AS rpm_total, "RpmSamples" AS rpm_samples
            FROM production_hourly_summaries
        )
        SELECT count(*) FROM (
            (SELECT * FROM expected EXCEPT SELECT * FROM actual)
            UNION ALL
            (SELECT * FROM actual EXCEPT SELECT * FROM expected)
        ) differences
        """),
    ("latest PASS records vs hourly output", """
        WITH expected AS (
            SELECT date_trunc('hour', "ResultAt" AT TIME ZONE 'Asia/Bangkok') AT TIME ZONE 'Asia/Bangkok' AS bucket,
                   "MachineId" AS machine, "WorkOrder" AS wo,
                   "ProcessType" AS process_type, "OperationCode" AS operation_code, count(*) AS output
            FROM serial_latest_results WHERE "Result" = 'PASS'
            GROUP BY bucket, machine, wo, process_type, operation_code
        ), actual AS (
            SELECT "BucketStart" AS bucket, "MachineId" AS machine, "WorkOrder" AS wo,
                   "ProcessType" AS process_type, "OperationCode" AS operation_code,
                   "Output" AS output
            FROM production_hourly_summaries WHERE "Output" <> 0
        )
        SELECT count(*) FROM (
            (SELECT * FROM expected EXCEPT SELECT * FROM actual)
            UNION ALL
            (SELECT * FROM actual EXCEPT SELECT * FROM expected)
        ) differences
        """),
    ("archived daily totals vs process summaries", """
        SELECT count(*) FROM work_order_process_summaries w
        LEFT JOIN (
            SELECT "WorkOrder" AS wo, "ProcessType" AS process_type, "OperationCode" AS operation_code,
                   sum("PassAttempts") AS pass, sum("FailAttempts") AS fail,
                   sum("Output") AS output
            FROM production_daily_summaries GROUP BY "WorkOrder", "ProcessType", "OperationCode"
        ) d ON d.wo = w."WorkOrder" AND d.process_type = w."ProcessType"
             AND d.operation_code = w."OperationCode"
        WHERE w."Status" = 'ARCHIVED' AND
              (coalesce(d.pass, 0) <> w."PassAttemptQty" OR coalesce(d.fail, 0) <> w."FailAttemptQty" OR
               coalesce(d.output, 0) <> w."CurrentPassQty")
        """),
    ("unarchived process counters vs raw/latest", """
        WITH attempts AS (
            SELECT "WorkOrder" AS wo, "ProcessType" AS process_type, "OperationCode" AS operation_code,
                   count(*) FILTER (WHERE "Result" = 'PASS') AS pass,
                   count(*) FILTER (WHERE "Result" = 'FAIL') AS fail
            FROM production_result_events
            WHERE "Disposition" = 'PRODUCTION'
            GROUP BY "WorkOrder", "ProcessType", "OperationCode"
        ), outputs AS (
            SELECT "WorkOrder" AS wo, "ProcessType" AS process_type, "OperationCode" AS operation_code,
                   count(*) AS output
            FROM serial_latest_results WHERE "Result" = 'PASS'
            GROUP BY "WorkOrder", "ProcessType", "OperationCode"
        )
        SELECT count(*) FROM work_order_process_summaries w
        LEFT JOIN attempts a ON a.wo = w."WorkOrder" AND a.process_type = w."ProcessType"
             AND a.operation_code = w."OperationCode"
        LEFT JOIN outputs o ON o.wo = w."WorkOrder" AND o.process_type = w."ProcessType"
             AND o.operation_code = w."OperationCode"
        WHERE w."Status" <> 'ARCHIVED' AND
              (coalesce(a.pass, 0) <> w."PassAttemptQty" OR
               coalesce(a.fail, 0) <> w."FailAttemptQty" OR
               coalesce(o.output, 0) <> w."CurrentPassQty")
        """)
};

var failed = false;
foreach (var check in checks)
{
    await using var command = new NpgsqlCommand(check.Sql, connection, transaction)
    {
        CommandTimeout = 120
    };
    var differences = Convert.ToInt64(await command.ExecuteScalarAsync());
    Console.WriteLine($"{check.Name}: {differences} differences");
    failed |= differences != 0;
}

var coverage = new (string Name, string Sql)[]
{
    ("serials with retests", """
        SELECT count(*) FROM (
            SELECT 1 FROM production_result_events
            GROUP BY "WorkOrder", "SerialNumber" HAVING count(*) > 1
        ) serials
        """),
    ("duplicate event IDs", """
        SELECT count(*) FROM (
            SELECT 1 FROM production_result_events
            GROUP BY "EventId" HAVING count(*) > 1
        ) events
        """),
    ("results received over 5 minutes after test time", """
        SELECT count(*) FROM production_result_events
        WHERE "ReceivedAt" > "ResultAt" + interval '5 minutes'
        """),
    ("serials with out-of-order test timestamps", """
        SELECT count(*) FROM (
            SELECT 1 FROM (
                SELECT "ResultAt", lag("ResultAt") OVER (
                    PARTITION BY "WorkOrder", "SerialNumber" ORDER BY "AttemptNo") AS previous_at
                FROM production_result_events
            ) attempts WHERE previous_at > "ResultAt"
        ) out_of_order
        """),
    ("archived work orders", "SELECT count(*) FROM work_orders WHERE \"Status\" = 'ARCHIVED'"),
};

Console.WriteLine("Coverage in this database:");
foreach (var item in coverage)
{
    await using var command = new NpgsqlCommand(item.Sql, connection, transaction)
    {
        CommandTimeout = 120
    };
    Console.WriteLine($"{item.Name}: {Convert.ToInt64(await command.ExecuteScalarAsync())}");
}

await transaction.RollbackAsync();
await RunIsolatedHourlyScenariosAsync(connection);
return failed ? 1 : 0;

static async Task RunIsolatedHourlyScenariosAsync(NpgsqlConnection connection)
{
    await using var transaction = await connection.BeginTransactionAsync();
    await using (var create = new NpgsqlCommand("""
        CREATE TEMP TABLE production_hourly_summaries
        (LIKE public.production_hourly_summaries INCLUDING ALL) ON COMMIT DROP
        """, connection, transaction))
        await create.ExecuteNonQueryAsync();

    var options = new DbContextOptionsBuilder<RotorMonitorDbContext>()
        .UseNpgsql(connection).Options;
    await using var db = new RotorMonitorDbContext(options);
    await db.Database.UseTransactionAsync(transaction);
    var service = new ProductionHourlySummaryService(db,
        Options.Create(new TimeOptions { PlantTimeZoneId = "Asia/Bangkok" }));
    var receivedAt = new DateTimeOffset(2026, 10, 17, 10, 0, 0, TimeSpan.Zero);
    var firstAt = new DateTimeOffset(2026, 10, 17, 8, 20, 0, TimeSpan.Zero);
    var secondAt = firstAt.AddHours(2);
    var backdatedAt = firstAt.AddHours(-1);

    await service.RecordAttemptAsync(firstAt, "AUDIT-M1", "AUDIT-WO", "ACTIVE_BALANCE", "ACTIVE_BALANCE", "PASS", 10, 1000,
        receivedAt, CancellationToken.None);
    await service.AdjustOutputAsync(firstAt, "AUDIT-M1", "AUDIT-WO", "ACTIVE_BALANCE", "ACTIVE_BALANCE", 1,
        receivedAt, CancellationToken.None);
    await service.RecordAttemptAsync(secondAt, "AUDIT-M2", "AUDIT-WO", "ACTIVE_BALANCE", "ACTIVE_BALANCE", "FAIL", 20, null,
        receivedAt, CancellationToken.None);
    await service.AdjustOutputAsync(firstAt, "AUDIT-M1", "AUDIT-WO", "ACTIVE_BALANCE", "ACTIVE_BALANCE", -1,
        receivedAt, CancellationToken.None);
    await service.RecordAttemptAsync(backdatedAt, "AUDIT-M1", "AUDIT-WO", "ACTIVE_BALANCE", "ACTIVE_BALANCE", "PASS", null, 900,
        receivedAt, CancellationToken.None);
    await service.AdjustOutputAsync(backdatedAt, "AUDIT-M1", "AUDIT-WO", "ACTIVE_BALANCE", "ACTIVE_BALANCE", 1,
        receivedAt, CancellationToken.None);

    await using var verify = new NpgsqlCommand("""
        SELECT coalesce(sum("PassAttempts"), 0), coalesce(sum("FailAttempts"), 0),
               coalesce(sum("Output"), 0), coalesce(sum("CycleTimeTotalSeconds"), 0),
               coalesce(sum("CycleTimeSamples"), 0), coalesce(sum("RpmTotal"), 0),
               coalesce(sum("RpmSamples"), 0), count(*)
        FROM production_hourly_summaries WHERE "WorkOrder" = 'AUDIT-WO'
        """, connection, transaction);
    bool passed;
    await using (var row = await verify.ExecuteReaderAsync())
    {
        await row.ReadAsync();
        passed = row.GetInt64(0) == 2 && row.GetInt64(1) == 1 &&
            row.GetInt64(2) == 1 && row.GetDecimal(3) == 30 &&
            row.GetInt64(4) == 2 && row.GetDecimal(5) == 1900 &&
            row.GetInt64(6) == 2 && row.GetInt64(7) == 3;
    }
    Console.WriteLine($"isolated retest and backdated-hour scenario: {(passed ? "PASS" : "FAIL")}");
    await transaction.RollbackAsync();
    if (!passed) throw new InvalidOperationException("Hourly summary scenario failed.");
}

sealed class RankingClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
