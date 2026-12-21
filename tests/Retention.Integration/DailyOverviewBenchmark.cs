using RotorMonitor.Api.Monitoring.Services;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;


internal static class DailyOverviewBenchmark
{
    public static async Task RunAsync(RotorMonitorDbContext seed, Func<RotorMonitorDbContext> createDb)
    {
        const int resultsPerDay = 150_000;
        const int dayCount = 3;
        var now = DateTimeOffset.UtcNow;
        var offset = TimeSpan.FromHours(7);
        var date = DateOnly.FromDateTime(now.ToOffset(offset).Date).AddDays(-dayCount);
        var start = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), offset).ToUniversalTime();
        var process = ProductionProcesses.ActiveBalance;
        var options = Options.Create(new TimeOptions());
        seed.Database.SetCommandTimeout(300);
        for (var i = 1; i <= 150; i++)
            seed.Machines.Add(new Machine { MachineId = $"BENCH-{i}", MachineName = $"Bench {i}",
                CreatedAt = now, UpdatedAt = now, FirstSeenAt = now, LastSeenAt = now });
        for (var i = 1; i <= 30; i++)
            seed.WorkOrders.Add(new WorkOrder { WorkOrderNumber = $"BENCH-{i}", Model = "BENCH",
                Status = "ACTIVE", TargetQty = resultsPerDay, CreatedAt = now, UpdatedAt = now });
        await seed.SaveChangesAsync();
        Console.WriteLine("Seeding raw events and hourly summaries in the isolated database.");
        await seed.Database.ExecuteSqlInterpolatedAsync($"""
            ALTER TABLE production_result_events DISABLE TRIGGER USER;
            WITH fixture_ids AS MATERIALIZED (
                SELECT (SELECT array_agg("Id" ORDER BY "Id") FROM machines) AS machines,
                       (SELECT array_agg("Id" ORDER BY "Id") FROM work_orders) AS orders
            )
            INSERT INTO production_result_events
                ("EventId","SchemaVersion","ProcessType","ResultAt","ReceivedAt","MachineRefId","WorkOrderRefId",
                 "OperatorId","SerialNumber","AttemptNo","Result","Disposition","CycleTimeSeconds","Shift")
            SELECT md5('daily-bench-' || d || '-' || g)::uuid,1,1,t.at,t.at,
                   ids.machines[1+g%150],ids.orders[1+(g/15000+d*10)%30],
                   'OP-' || (1 + (g/150 + g) % 75), 'BENCH-' || d || '-' || g,1,
                   CASE WHEN g%20=0 THEN 3 WHEN g%20=1 THEN 2 ELSE 1 END,1,12,1
            FROM generate_series(0,{dayCount - 1}) d CROSS JOIN generate_series(0,{resultsPerDay - 1}) g
            CROSS JOIN fixture_ids ids
            CROSS JOIN LATERAL (SELECT {start} + d*interval '1 day' + g*interval '0.576 seconds' AS at) t;

            ALTER TABLE production_result_events ENABLE TRIGGER USER;
            """);
        Console.WriteLine("Raw events seeded. Building hourly summaries.");
        await seed.Database.ExecuteSqlRawAsync("""
            INSERT INTO operator_hourly_summaries
                ("BucketStart","OperatorId","MachineRefId","WorkOrderRefId","ProcessType","PassAttempts",
                 "MaterialFailAttempts","TestFailAttempts","Output","CycleTimeTotalSeconds","CycleTimeSamples","UpdatedAt")
            SELECT date_trunc('hour',"ResultAt"),"OperatorId","MachineRefId","WorkOrderRefId","ProcessType",
                count(*) FILTER (WHERE "Result"=1),count(*) FILTER (WHERE "Result"=2),count(*) FILTER (WHERE "Result"=3),
                count(*) FILTER (WHERE "Result"=1),sum("CycleTimeSeconds"),count(*),max("ReceivedAt")
            FROM production_result_events GROUP BY 1,2,3,4,5;

            INSERT INTO production_hourly_summaries
                ("BucketStart","MachineRefId","WorkOrderRefId","ProcessType","PassAttempts","FailAttempts",
                 "TestFailAttempts","Output","CycleTimeTotalSeconds","CycleTimeSamples","RpmTotal","RpmSamples","UpdatedAt")
            SELECT "BucketStart","MachineRefId","WorkOrderRefId","ProcessType",sum("PassAttempts"),
                sum("MaterialFailAttempts"),sum("TestFailAttempts"),sum("Output"),sum("CycleTimeTotalSeconds"),
                sum("CycleTimeSamples"),0,0,max("UpdatedAt")
            FROM operator_hourly_summaries GROUP BY 1,2,3,4;
            ANALYZE;
            """);
        Console.WriteLine($"Seeded {await seed.ProductionResultEvents.CountAsync()} results, {resultsPerDay}/day, " +
            $"{await seed.OperatorHourlySummaries.CountAsync()} operator-hour rows.");

        using var cache = new MemoryCache(new MemoryCacheOptions());
        async Task<byte[]> Read(string operation, int day, HistoricalDashboardCache? historicalCache = null)
        {
            await using var db = createDb();
            var from = start.AddDays(day);
            var period = new OperatorPerformancePeriod(from, from.AddDays(1), process);
            var operators = new OperatorPerformanceService(db, TimeProvider.System, historicalCache, options);
            var payload = operation switch
            {
                "overview" => await new DashboardQueryService(db, cache, TimeProvider.System, options,
                    historicalCache: historicalCache)
                    .GetOverviewAsync(default, 1, process, date.AddDays(day)),
                "ranking" => await operators.GetLeaderboardAsync(period, 4, default),
                _ => await operators.GetOperatorAsync("OP-1", period, 1, 20, default),
            };
            if (payload is null) throw new InvalidOperationException($"No benchmark data for {operation}.");
            return JsonSerializer.SerializeToUtf8Bytes(payload);
        }

        var operations = new[] { "overview", "ranking", "popup" };
        foreach (var operation in operations)
        {
            using var result = JsonDocument.Parse(await Read(operation, 0));
            if (operation == "overview")
            {
                var production = result.RootElement.GetProperty("production");
                var total = production.GetProperty("passAttempts").GetInt32() +
                    production.GetProperty("failAttempts").GetInt32() +
                    production.GetProperty("testFailAttempts").GetInt32();
                if (total != resultsPerDay)
                    throw new InvalidOperationException($"Overview fixture total did not reconcile: {total}.");
            }
        }

        foreach (var useCache in new[] { false, true })
        foreach (var users in new[] { 1, 10, 30 })
        {
            using var historicalCache = useCache ? new HistoricalDashboardCache() : null;
            var samples = new ConcurrentDictionary<string, ConcurrentBag<double>>();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var jobs = Enumerable.Range(0, users).Select(async user =>
            {
                await gate.Task;
                for (var turn = 0; turn < 5; turn++)
                {
                    foreach (var operation in operations)
                    {
                        var timer = Stopwatch.StartNew();
                        await Read(operation, (user + turn) % dayCount, historicalCache);
                        samples.GetOrAdd(operation, _ => []).Add(timer.Elapsed.TotalMilliseconds);
                    }
                }
            }).ToArray();
            gate.SetResult();
            await Task.WhenAll(jobs);
            foreach (var operation in operations)
            {
                var values = samples[operation].Order().ToArray();
                double P(double percentile) => values[(int)Math.Ceiling(values.Length * percentile) - 1];
                Console.WriteLine($"{(useCache ? "cached" : "uncached"),-8} | {users,2} users | {operation,-8} | n={values.Length,3} | " +
                    $"p50={P(.50):F1} ms | p95={P(.95):F1} ms | max={values[^1]:F1} ms");
            }
        }
    }
}
