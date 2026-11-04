using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using Npgsql;

const int machineCount = 100;
var resultsPerMachine = int.TryParse(Environment.GetEnvironmentVariable("LOAD_RESULTS_PER_MACHINE"), out var configuredResults)
    ? configuredResults : 20;
const string prefix = "LOAD100-";
var baseUrl = Environment.GetEnvironmentVariable("LOAD_BASE_URL") ?? "http://127.0.0.1:5098";
var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__RotorMonitor");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("ConnectionStrings__RotorMonitor is required.");

await CleanupAsync(connectionString);
if (args.Contains("--cleanup-only", StringComparer.OrdinalIgnoreCase))
{
    Console.WriteLine("Synthetic LOAD100 data cleaned up.");
    return 0;
}
await SeedWorkOrdersAsync(connectionString);

using var http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(30) };
var latencies = new ConcurrentBag<double>();
var statuses = new ConcurrentDictionary<int, int>();
var started = Stopwatch.StartNew();

await Parallel.ForEachAsync(Enumerable.Range(1, machineCount),
    new ParallelOptions { MaxDegreeOfParallelism = machineCount }, async (machine, token) =>
    {
        var machineId = $"{prefix}M{machine:000}";
        var workOrder = $"{prefix}WO{machine:000}";
        var processType = machine <= machineCount / 2 ? "ACTIVE_BALANCE" : "AUTO_INSERT_MAGNET_RUBBER";
        await SendHeartbeatAsync(http, machineId, processType, statuses, latencies, token);
        for (var result = 1; result <= resultsPerMachine; result++)
        {
            var eventId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var payload = new
            {
                eventId,
                resultAt = now,
                processType,
                operationCode = processType,
                machine = new
                {
                    machineId,
                    machineName = $"Load test machine {machine:000}",
                    groupName = "LOAD_TEST",
                    lineName = machine <= 50 ? "BALANCE" : "INSERT",
                    stationName = $"ST-{machine:000}",
                    operatorId = "LOAD_TEST",
                    macAddress = $"02A100{machine:X6}"
                },
                production = new
                {
                    workOrder,
                    serialNumber = $"{prefix}SN{machine:000}-{result:000000}",
                    partNo = "LOAD-PART",
                    partName = "Production load-test part"
                },
                program = new { subProgram = "LOAD", subProgramVersion = "1.0" },
                balanceResult = new
                {
                    result = "PASS",
                    cycleTimeSeconds = 12.0m,
                    failure = (object?)null,
                    measurements = processType == "ACTIVE_BALANCE" ? new { RPM_Ref = 1500m } : null
                },
                traceability = (object?)null,
                source = new { sourceLogId = $"{prefix}{eventId:N}", testItemFilePath = (string?)null, logDataFilePath = (string?)null }
            };
            var watch = Stopwatch.StartNew();
            using var response = await http.PostAsJsonAsync("/production-results", payload, token);
            watch.Stop();
            latencies.Add(watch.Elapsed.TotalMilliseconds);
            statuses.AddOrUpdate((int)response.StatusCode, 1, (_, count) => count + 1);
        }
    });

started.Stop();
var sorted = latencies.Order().ToArray();
var expectedResults = machineCount * resultsPerMachine;
var stored = await CountStoredResultsAsync(connectionString);
Console.WriteLine($"Duration: {started.Elapsed.TotalSeconds:F2}s");
Console.WriteLine($"Machines: {machineCount}; result requests: {expectedResults}; heartbeat requests: {machineCount}");
Console.WriteLine($"Throughput: {(expectedResults + machineCount) / started.Elapsed.TotalSeconds:F1} requests/s");
Console.WriteLine($"Latency ms p50={Percentile(sorted, 0.50):F1} p95={Percentile(sorted, 0.95):F1} p99={Percentile(sorted, 0.99):F1} max={sorted.LastOrDefault():F1}");
Console.WriteLine($"HTTP statuses: {string.Join(", ", statuses.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}"))}");
Console.WriteLine($"Stored results by disposition: {string.Join(", ", stored.Select(x => $"{x.Key}={x.Value}"))}");

var productionStored = stored.GetValueOrDefault("PRODUCTION");
var failed = statuses.Any(x => x.Key is < 200 or >= 300) || productionStored != expectedResults;
if (!args.Contains("--keep-data", StringComparer.OrdinalIgnoreCase))
{
    await CleanupAsync(connectionString);
    Console.WriteLine("Synthetic LOAD100 data cleaned up.");
}
return failed ? 1 : 0;

static async Task SendHeartbeatAsync(HttpClient http, string machineId, string processType,
    ConcurrentDictionary<int, int> statuses, ConcurrentBag<double> latencies, CancellationToken token)
{
    var watch = Stopwatch.StartNew();
    using var response = await http.PostAsJsonAsync("/machines/heartbeat",
        new { machineId, macAddress = $"02A100{int.Parse(machineId[^3..]):X6}", status = "RUN", processType }, token);
    watch.Stop();
    latencies.Add(watch.Elapsed.TotalMilliseconds);
    statuses.AddOrUpdate((int)response.StatusCode, 1, (_, count) => count + 1);
}

static double Percentile(double[] values, double percentile) =>
    values.Length == 0 ? 0 : values[(int)Math.Ceiling(percentile * values.Length) - 1];

static async Task SeedWorkOrdersAsync(string connectionString)
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand("""
        INSERT INTO work_orders
            ("WorkOrderNumber", "Model", "TargetQty", "ActualQty", "CurrentPassQty", "CurrentFailQty",
             "PassAttemptQty", "FailAttemptQty", "Status", "CreatedAt", "UpdatedAt")
        SELECT 'LOAD100-WO' || lpad(g::text, 3, '0'), 'LOAD-MODEL', 100000, 0, 0, 0, 0, 0,
               'ACTIVE', now(), now()
        FROM generate_series(1, 100) g
        """, connection);
    await command.ExecuteNonQueryAsync();
}

static async Task<Dictionary<string, int>> CountStoredResultsAsync(string connectionString)
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = new NpgsqlCommand("""
        SELECT "Disposition", count(*)::int FROM production_result_events
        WHERE "WorkOrder" LIKE 'LOAD100-%' GROUP BY "Disposition"
        """, connection);
    var results = new Dictionary<string, int>();
    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync()) results[reader.GetString(0)] = reader.GetInt32(1);
    return results;
}

static async Task CleanupAsync(string connectionString)
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var transaction = await connection.BeginTransactionAsync();
    await using var command = new NpgsqlCommand("""
        DELETE FROM production_issue_actions WHERE "ProductionIssueId" IN
            (SELECT "Id" FROM production_issues WHERE "WorkOrder" LIKE 'LOAD100-%');
        DELETE FROM production_issues WHERE "WorkOrder" LIKE 'LOAD100-%';
        DELETE FROM machine_production_run_operators WHERE "MachineProductionRunId" IN
            (SELECT "Id" FROM machine_production_runs WHERE "WorkOrder" LIKE 'LOAD100-%');
        DELETE FROM machine_activity_events WHERE "WorkOrder" LIKE 'LOAD100-%';
        DELETE FROM machine_production_runs WHERE "WorkOrder" LIKE 'LOAD100-%';
        DELETE FROM serial_latest_results WHERE "WorkOrder" LIKE 'LOAD100-%';
        DELETE FROM balance_result_details WHERE "ProductionResultEventId" IN
            (SELECT "Id" FROM production_result_events WHERE "WorkOrder" LIKE 'LOAD100-%');
        DELETE FROM production_result_events WHERE "WorkOrder" LIKE 'LOAD100-%';
        DELETE FROM production_hourly_summaries WHERE "WorkOrder" LIKE 'LOAD100-%';
        DELETE FROM production_daily_summaries WHERE "WorkOrder" LIKE 'LOAD100-%';
        DELETE FROM work_order_shift_summaries WHERE "WorkOrder" LIKE 'LOAD100-%';
        DELETE FROM work_order_production_scopes WHERE "WorkOrder" LIKE 'LOAD100-%';
        DELETE FROM work_order_process_summaries WHERE "WorkOrder" LIKE 'LOAD100-%';
        DELETE FROM machine_status_events WHERE "MachineId" LIKE '02A100%';
        DELETE FROM machine_states WHERE "MachineId" LIKE '02A100%';
        DELETE FROM machines WHERE "MachineId" LIKE '02A100%';
        DELETE FROM work_orders WHERE "WorkOrderNumber" LIKE 'LOAD100-%';
        """, connection, transaction);
    await command.ExecuteNonQueryAsync();
    await transaction.CommitAsync();
}
