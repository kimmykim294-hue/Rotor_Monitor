using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Services;

// Deliberately refuses application configuration and remote databases.
// Each run creates a new DB in a separately started localhost test cluster.
var database = "rotor_checks_" + Guid.NewGuid().ToString("N");
var connection = new NpgsqlConnectionStringBuilder {
    Host = "127.0.0.1", Port = int.TryParse(Environment.GetEnvironmentVariable("ROTOR_TEST_PORT"), out var testPort) ? testPort : 55439,
    Username = "rotor_test", Database = database
};
var faults = new Faults();
var services = new ServiceCollection();
services.AddLogging();
services.AddSingleton<PerformanceMetrics>();
services.AddSignalR();
services.AddSingleton(TimeProvider.System);
services.Configure<RetentionOptions>(_ => { });
services.Configure<TimeOptions>(_ => { });
services.Configure<ShiftScheduleOptions>(_ => { });
services.AddDbContext<RotorMonitorDbContext>(options => options.UseNpgsql(connection.ToString()).AddInterceptors(faults));
services.AddScoped<ShiftResolver>();
services.AddScoped<ProductionResultService>();
services.AddScoped<MachineRegistrationService>();
services.AddScoped<MachineProductionHistoryService>();
services.AddScoped<MachineActivityTimelineService>();
services.AddScoped<ProductionHourlySummaryService>();
services.AddScoped<ProductionIssueService>();
services.AddScoped<WorkOrderAutoProvisionService>();
services.AddScoped<ExternalWorkOrderClient>(provider => new(new HttpClient(), provider.GetRequiredService<ILogger<ExternalWorkOrderClient>>()));
await using var provider = services.BuildServiceProvider();
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var token = timeout.Token;
async Task WithDb(Func<RotorMonitorDbContext, Task> action) {
    await using var scope = provider.CreateAsyncScope();
    await action(scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>());
}
await WithDb(db => db.Database.MigrateAsync(token));
Console.WriteLine($"Isolated test database: {database}");
async Task Seed(string wo) => await WithDb(async db => {
    db.WorkOrders.Add(new WorkOrder { WorkOrderNumber = wo, Model = "TEST", TargetQty = 100000, Status = "ACTIVE", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
    await db.SaveChangesAsync(token);
});
ProductionResultRequest Request(string wo, string source, string machine = "TEST-MC") => new(
    Guid.NewGuid(), DateTimeOffset.UtcNow,
    new(machine, machine, "TEST", "TEST", "TEST", "TEST", "00-11-22-33-44-55"),
    new(wo, source, null, null), null, new("PASS", 1, null, null), null, new(source, null, null));
async Task<ProductionResultAcceptedResponse> Send(ProductionResultRequest request) {
    await using var scope = provider.CreateAsyncScope();
    return await scope.ServiceProvider.GetRequiredService<ProductionResultService>().AcceptAsync(request, token);
}
static void Check(bool value, string label) { if (!value) throw new Exception(label); Console.WriteLine("PASS: " + label); }
async Task Purge() {
    var worker = new RetentionWorker(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, provider.GetRequiredService<ILogger<RetentionWorker>>());
    var method = typeof(RetentionWorker).GetMethod("PurgeExpiredWorkOrdersAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
    await (Task)method.Invoke(worker, [token])!;
}
async Task Expire(string wo) => await WithDb(async db => {
    await db.WorkOrders.Where(x => x.WorkOrderNumber == wo)
        .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "COMPLETED").SetProperty(x => x.PurgeAfter, DateTimeOffset.UtcNow.AddDays(-1)), token);
    await db.WorkOrderProcessSummaries.Where(x => x.WorkOrder == wo)
        .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "COMPLETED").SetProperty(x => x.PurgeAfter, DateTimeOffset.UtcNow.AddDays(-1)), token);
});

await Seed("DUPLICATES");
var original = Request("DUPLICATES", "log-1");
await Send(original);
Check((await Send(original)).Duplicate, "same EventId returns duplicate");
try { await Send(original with { EventId = Guid.NewGuid() }); throw new Exception("Source conflict not detected"); }
catch (SourceLogConflictException) { Console.WriteLine("PASS: reused source with a new EventId is a conflict"); }
await WithDb(async db => Check(await db.ProductionResultEvents.CountAsync(token) == 1 &&
    (await db.WorkOrders.SingleAsync(token)).PassAttemptQty == 1, "duplicates/conflicts leave raw rows and counters unchanged"));

faults.Failures = 1;
await Send(Request("DUPLICATES", "retry-once"));
await WithDb(async db => Check(await db.ProductionResultEvents.CountAsync(token) == 2 &&
    (await db.WorkOrders.SingleAsync(token)).PassAttemptQty == 2, "serialization retry rolls back an already inserted raw event"));
faults.Failures = 10;
try { await Send(Request("DUPLICATES", "retry-exhausted")); throw new Exception("Retry limit not enforced"); }
catch (ProductionBusyException) { Console.WriteLine("PASS: exhausted retries return a retryable busy error"); }
faults.Failures = 0;
await WithDb(async db => Check(await db.ProductionResultEvents.CountAsync(token) == 2, "exhausted retries leave no partial events"));

var concurrent = Request("DUPLICATES", "parallel-duplicate");
var duplicates = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send(concurrent)));
Check(duplicates.Count(x => !x.Duplicate) == 1, "parallel duplicate requests count exactly once");

await Seed("CYCLE-VALIDATION");
await Send(Request("CYCLE-VALIDATION", "valid-cycle") with
{
    BalanceResult = new("PASS", 12.5m, null, null)
});
await Send(Request("CYCLE-VALIDATION", "negative-cycle") with
{
    BalanceResult = new("FAIL", -999m, null, null)
});
await Send(Request("CYCLE-VALIDATION", "missing-cycle") with
{
    BalanceResult = new("PASS", null, null, null)
});
await WithDb(async db =>
{
    var summary = await db.ProductionHourlySummaries.SingleAsync(x => x.WorkOrder == "CYCLE-VALIDATION", token);
    Check(summary.PassAttempts == 2 && summary.FailAttempts == 1,
        "valid, missing and negative cycle-time attempts still contribute to PASS/FAIL");
    Check(summary.CycleTimeTotalSeconds == 12.5m && summary.CycleTimeSamples == 1,
        "cycle-time aggregates exclude missing and negative samples");
    Check(await db.ProductionResultEvents.AnyAsync(x => x.WorkOrder == "CYCLE-VALIDATION" && x.CycleTimeSeconds < 0, token),
        "invalid source duration remains available as raw diagnostic evidence");
});

await Seed("ARCHIVE-FIRST");
await Send(Request("ARCHIVE-FIRST", "archive-original"));
await Expire("ARCHIVE-FIRST");
faults.ArmArchiveGate();
var purge = Purge();
await faults.Entered.Task.WaitAsync(token);
var late = Send(Request("ARCHIVE-FIRST", "late-result"));
await Task.Delay(150, token);
Check(!late.IsCompleted, "ingestion waits while retention owns the WO lock");
faults.Release.TrySetResult();
await purge;
await late;
await WithDb(async db => {
    Check((await db.WorkOrders.SingleAsync(x => x.WorkOrderNumber == "ARCHIVE-FIRST", token)).Status == "ARCHIVED", "retention completes atomically");
    Check(await db.ProductionDailySummaries.Where(x => x.WorkOrder == "ARCHIVE-FIRST").SumAsync(x => x.PassAttempts, token) == 1, "archive preserves original production count");
    Check(await db.ProductionResultEvents.CountAsync(x => x.WorkOrder == "ARCHIVE-FIRST" && x.Disposition == "ARCHIVED_LATE", token) == 1, "result arriving during archive survives as archived-late evidence");
});
await Purge();
await WithDb(async db => Check(await db.ProductionDailySummaries.Where(x => x.WorkOrder == "ARCHIVE-FIRST").SumAsync(x => x.PassAttempts, token) == 1, "repeated retention does not overwrite archived totals"));
await Seed("INGEST-FIRST");
await Send(Request("INGEST-FIRST", "ingest-original"));
await Expire("INGEST-FIRST");
faults.ArmInsertGate();
var incoming = Send(Request("INGEST-FIRST", "ingest-before-archive"));
await faults.Entered.Task.WaitAsync(token);
var waitingPurge = Purge();
await Task.Delay(150, token);
Check(!waitingPurge.IsCompleted, "retention waits for an in-flight ingestion transaction");
faults.Release.TrySetResult();
await incoming;
await waitingPurge;
await WithDb(async db => Check(await db.ProductionDailySummaries.Where(x => x.WorkOrder == "INGEST-FIRST").SumAsync(x => x.PassAttempts, token) == 2 &&
    !await db.ProductionResultEvents.AnyAsync(x => x.WorkOrder == "INGEST-FIRST", token), "ingestion committed first is included before raw data is purged"));
Check(ProductionConcurrency.IsRetryable(new DbUpdateException("wrapped", new PostgresException("deadlock", "ERROR", "ERROR", "40P01"))), "wrapped deadlocks are retryable");
Check(!ProductionConcurrency.IsRetryable(new PostgresException("unique", "ERROR", "ERROR", "23505")), "unique conflicts are not blindly retried");
await WithDb(async db => Check(await db.WorkOrderGroupMachines.Where(x => x.WorkOrder == "DUPLICATES").SumAsync(x => x.PassQty, token) == 3,
    "group counters remain correct after retries and parallel duplicate ingestion"));
foreach (var enabled in new[] { false, true })
{
    var wo = enabled ? "BENCH-GROUPS" : "BENCH-BASELINE";
    await Seed(wo);
    // This executable only connects to its newly created DB in the disposable cluster.
    await WithDb(db => db.Database.ExecuteSqlRawAsync(enabled
        ? "ALTER TABLE production_result_events ENABLE TRIGGER project_group_after_insert"
        : "ALTER TABLE production_result_events DISABLE TRIGGER project_group_after_insert", token));
    var measurements = new List<double>();
    try
    {
        for (var i = 0; i < 60; i++)
        {
            var watch = Stopwatch.StartNew(); await Send(Request(wo, wo + "-bench-" + i));
            if (i >= 10) measurements.Add(watch.Elapsed.TotalMilliseconds);
        }
    }
    finally { await WithDb(db => db.Database.ExecuteSqlRawAsync("ALTER TABLE production_result_events ENABLE TRIGGER project_group_after_insert", token)); }
    measurements.Sort();
    Console.WriteLine($"AcceptAsync {(enabled ? "with group projection" : "baseline")}: median {measurements[25]:F1} ms; p95 {measurements[47]:F1} ms (50 measured events after warm-up, single machine, isolated DB).");
}
Console.WriteLine("All checks passed. Test data is retained in the isolated local cluster for inspection.");

sealed class Faults : DbCommandInterceptor {
    public int Failures;
    private bool archiveGate;
    private bool insertGate;
    public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void ArmArchiveGate() => archiveGate = true;
    public void ArmInsertGate() {
        Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        insertGate = true;
    }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) {
        if (command.CommandText.Contains("INSERT INTO production_hourly_summaries") && Failures > 0) {
            Failures--;
            throw new PostgresException("injected serialization failure", "ERROR", "ERROR", "40001");
        }
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }
    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) {
        if ((archiveGate && command.CommandText.Contains("FROM production_result_events") && command.CommandText.Contains("GROUP BY")) ||
            (insertGate && command.CommandText.Contains("INSERT INTO production_result_events"))) {
            archiveGate = false;
            insertGate = false;
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
        }
        return result;
    }
}
