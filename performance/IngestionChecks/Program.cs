using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.MES.Services;
using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Planning.Services;
using RotorMonitor.Api.Production.Services;
using System.Data.Common;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;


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
services.Configure<DatabaseMonitoringOptions>(_ => { });
services.Configure<PlanningOptions>(_ => { });
services.AddSingleton<IHttpClientFactory>(new PlanningFakeHttpClientFactory());
services.AddDbContext<RotorMonitorDbContext>(options => options.UseNpgsql(connection.ToString()).AddInterceptors(faults));
services.AddScoped<ShiftResolver>();
services.AddScoped<ProductionResultService>();
services.AddScoped<MachineRegistrationService>();
services.AddScoped<MachineProductionHistoryService>();
services.AddScoped<MachineActivityTimelineService>();
services.AddScoped<ProductionHourlySummaryService>();
services.AddScoped<ProductionIssueService>();
services.AddScoped<WorkOrderAutoProvisionService>();
services.AddScoped<RetentionMaintenanceService>();
services.AddScoped<DatabaseDiagnosticsService>();
services.AddScoped<PlanningPreparationService>();
services.AddScoped<ExternalWorkOrderClient>(provider => new(new HttpClient(), provider.GetRequiredService<ILogger<ExternalWorkOrderClient>>()));
await using var provider = services.BuildServiceProvider();
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var token = timeout.Token;
var planningApi = new PlanningApiClient(new HttpClient(new PlanningScheduleFakeHandler())
    { BaseAddress = new Uri("http://planning.test/") },
    Microsoft.Extensions.Options.Options.Create(new PlanningOptions()),
    Microsoft.Extensions.Logging.Abstractions.NullLogger<PlanningApiClient>.Instance);
var scheduleRows = await planningApi.GetSchedulesAsync(DateTimeOffset.UtcNow,
    DateTimeOffset.UtcNow.AddDays(1), "test-token", token);
Check(scheduleRows.Single().TargetQty == 0 && scheduleRows.Single().WorkOrderNumber == "WO-1",
    "schedule discovery ignores targetQty and retains upcoming WO metadata");
async Task WithDb(Func<RotorMonitorDbContext, Task> action) {
    await using var scope = provider.CreateAsyncScope();
    await action(scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>());
}
await WithDb(db => db.Database.MigrateAsync(token));
Console.WriteLine($"Isolated test database: {database}");
await using (var diagnosticsScope = provider.CreateAsyncScope())
{
    await diagnosticsScope.ServiceProvider.GetRequiredService<DatabaseDiagnosticsService>().GetAsync(token);
    Console.WriteLine("PASS: database diagnostics and monitoring alert queries execute on the current schema");
}
async Task Seed(string wo) => await WithDb(async db => {
    db.WorkOrders.Add(new WorkOrder { WorkOrderNumber = wo, Model = "TEST", TargetQty = 100000, Status = "ACTIVE", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
    await db.SaveChangesAsync(token);
});
async Task SeedTargets(string wo, params (string Part, int Qty)[] targets) => await WithDb(async db => {
    var id = await db.WorkOrders.Where(x => x.WorkOrderNumber == wo).Select(x => x.Id).SingleAsync(token);
    foreach (var target in targets)
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO work_order_part_targets(work_order_id,part_no,plan_qty,first_result_at,resolved_at,lookup_status)
            VALUES ({id},{target.Part},{target.Qty},now(),now(),{(short)2})
            """, token);
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO work_order_part_catalogs(work_order_id,loaded_at,part_count)
        VALUES ({id},now(),{targets.Length})
        """, token);
});
ProductionResultRequest Request(string wo, string source, string machine = "TEST-MC", string mac = "00-11-22-33-44-55") => new(
    Guid.NewGuid(), DateTimeOffset.UtcNow,
    new(machine, "TEST", "TEST", mac),
    new(wo, source, null, null), new("PASS", 1, null, null));
async Task<ProductionResultAcceptedResponse> Send(ProductionResultRequest request) {
    await using var scope = provider.CreateAsyncScope();
    return await scope.ServiceProvider.GetRequiredService<ProductionResultService>().AcceptAsync(request, token);
}
static void Check(bool value, string label) { if (!value) throw new Exception(label); Console.WriteLine("PASS: " + label); }
async Task Purge() {
    await using var scope = provider.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<RetentionMaintenanceService>().RunOnceAsync(token);
}
async Task Expire(string wo) => await WithDb(async db => {
    var expiredAt = DateTimeOffset.UtcNow.AddDays(-100);
    var workOrderId = await db.WorkOrders.Where(x => x.WorkOrderNumber == wo).Select(x => x.Id).SingleAsync(token);
    await db.WorkOrders.Where(x => x.WorkOrderNumber == wo)
        .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "COMPLETED")
            .SetProperty(x => x.CompletedAt, expiredAt).SetProperty(x => x.PurgeAfter, DateTimeOffset.UtcNow.AddDays(-1))
            .SetProperty(x => x.LastResultAt, expiredAt), token);
    await db.WorkOrderProcessSummaries.Where(x => x.WorkOrderRecord!.WorkOrderNumber == wo)
        .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, "COMPLETED")
            .SetProperty(x => x.CompletedAt, expiredAt).SetProperty(x => x.PurgeAfter, DateTimeOffset.UtcNow.AddDays(-1))
            .SetProperty(x => x.LastResultAt, expiredAt), token);
    await db.MachineStates.Where(x => x.CurrentWorkOrderRefId == workOrderId)
        .ExecuteUpdateAsync(set => set.SetProperty(x => x.CurrentWorkOrderRefId, (long?)null), token);
    await db.MachineProcessStates.Where(x => x.CurrentWorkOrderRefId == workOrderId)
        .ExecuteUpdateAsync(set => set.SetProperty(x => x.CurrentWorkOrderRefId, (long?)null), token);
});

await Seed("DUPLICATES");
var original = Request("DUPLICATES", "log-1");
await Send(original);
Check((await Send(original)).Duplicate, "same EventId returns duplicate");
await WithDb(async db => Check(await db.ProductionResultEvents.CountAsync(token) == 1 &&
    (await db.WorkOrderProcessSummaries.SingleAsync(token)).PassAttemptQty == 1, "duplicate EventId leaves raw rows and counters unchanged"));

faults.Failures = 1;
await Send(Request("DUPLICATES", "retry-once"));
await WithDb(async db => Check(await db.ProductionResultEvents.CountAsync(token) == 2 &&
    (await db.WorkOrderProcessSummaries.SingleAsync(token)).PassAttemptQty == 2, "serialization retry rolls back an already inserted raw event"));
faults.Failures = 10;
try { await Send(Request("DUPLICATES", "retry-exhausted")); throw new Exception("Retry limit not enforced"); }
catch (ProductionBusyException) { Console.WriteLine("PASS: exhausted retries return a retryable busy error"); }
faults.Failures = 0;
await WithDb(async db => Check(await db.ProductionResultEvents.CountAsync(token) == 2, "exhausted retries leave no partial events"));

var concurrent = Request("DUPLICATES", "parallel-duplicate");
var duplicates = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send(concurrent)));
Check(duplicates.Count(x => !x.Duplicate) == 1, "parallel duplicate requests count exactly once");

await using (var planningScope = provider.CreateAsyncScope())
{
    var now = DateTimeOffset.UtcNow;
    using var login = JsonDocument.Parse("{}");
    var session = new StoredMesSession(new MesSession
    {
        IsActive = true, Token = "mes", EmployeeId = "TEST", ExpiresAt = now.AddHours(1)
    }, login.RootElement.Clone(), "access-token", now.AddHours(1));
    var source = new PlanningScheduleSource(9001, "SCH-9001", "PLANNED-WO", "MODEL-PLANNED", 0,
        "AHF_01", "ROUTE-01", now.AddDays(1), null, now, ScheduleFlag.InProduction);
    var planningService = planningScope.ServiceProvider.GetRequiredService<PlanningPreparationService>();
    Check(await planningService.DiscoverAsync(source, token), "planning discovery persists new schedules without blocking on WO detail");
    var planningDb = planningScope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
    var prepared = await planningDb.PlanningSchedules.Include(x => x.WorkOrderRecord).SingleAsync(x => x.SourceScheduleId == 9001, token);
    Check(prepared.PreparationStatus == "DISCOVERED" && !prepared.PartTargetsReady,
        "planning discovery and preparation are independent job stages");
    planningDb.ChangeTracker.Clear();
    Check(await planningService.PrepareAsync(prepared.Id, session, token),
        "planning preparation claims and prepares a discovered schedule");
    planningDb.ChangeTracker.Clear();
    prepared = await planningDb.PlanningSchedules.Include(x => x.WorkOrderRecord).SingleAsync(x => x.SourceScheduleId == 9001, token);
    var targetTotal = await planningDb.Database.SqlQuery<int>($"""
        SELECT sum(plan_qty)::integer AS "Value" FROM work_order_part_targets WHERE work_order_id={prepared.WorkOrderRefId}
        """).SingleAsync(token);
    Check(prepared.PreparationStatus == "READY" && prepared.ReadyForProduction &&
          prepared.WorkOrderRecord!.TargetQty == 1000 && targetTotal == 3000,
        "planning keeps WO target separate from a larger summed Part target");
    Check(!await planningService.PrepareAsync(prepared.Id, session, token), "unchanged prepared schedule is idempotent");
    var stale = source with { Model = "STALE-MODEL", TargetQty = 1, SourceUpdatedAt = now.AddMinutes(-1) };
    Check(!await planningService.DiscoverAsync(stale, token), "older planning snapshots are ignored");
    planningDb.ChangeTracker.Clear();
    prepared = await planningDb.PlanningSchedules.Include(x => x.WorkOrderRecord)
        .SingleAsync(x => x.SourceScheduleId == 9001, token);
    Check(prepared.WorkOrderRecord!.Model == "MODEL-PLANNED" && prepared.WorkOrderRecord.TargetQty == 1000,
        "older planning snapshots cannot overwrite WO metadata");

    var pendingTarget = new PlanningScheduleSource(9002, "SCH-9002", "PLANNED-WAITING-TARGET",
        "MODEL-PENDING", 0, "AHF_02", "ROUTE-02", now.AddDays(2), null, now, ScheduleFlag.InProduction);
    Check(await planningService.DiscoverAsync(pendingTarget, token),
        "planning accepts a schedule whose production target is not available yet");
    planningDb.ChangeTracker.Clear();
    var staged = await planningDb.PlanningSchedules.AsNoTracking()
        .SingleAsync(x => x.SourceScheduleId == 9002, token);
    Check(staged.PreparationStatus == "DISCOVERED" && staged.WorkOrderRefId == null &&
          !await planningDb.WorkOrders.AnyAsync(x => x.WorkOrderNumber == "PLANNED-WAITING-TARGET", token),
        "schedule discovery does not create a production WO from schedule targetQty");
    Check(await planningService.PrepareAsync(staged.Id, session, token),
        "WO detail supplies targets during preparation");
    planningDb.ChangeTracker.Clear();
    staged = await planningDb.PlanningSchedules.AsNoTracking()
        .SingleAsync(x => x.SourceScheduleId == 9002, token);
    var stagedPartTotal = await planningDb.Database.SqlQuery<int>($"""
        SELECT sum(plan_qty)::integer AS "Value" FROM work_order_part_targets
        WHERE work_order_id={staged.WorkOrderRefId}
        """).SingleAsync(token);
    Check(staged.PreparationStatus == "READY" && staged.PartTargetsReady && staged.TargetQtySnapshot == 1000 &&
          stagedPartTotal == 3000 && await planningDb.WorkOrders.AnyAsync(x =>
              x.WorkOrderNumber == "PLANNED-WAITING-TARGET" && x.TargetQty == 1000, token),
        "detail root targetQty creates the WO and only ROTOR item targets are stored");

    var unopened = new PlanningScheduleSource(9003, "SCH-9003", "PLANNED-NOT-OPEN", "MODEL-PENDING", 0,
        "STF_01", null, now.AddDays(3), null, now, ScheduleFlag.Unproduced);
    Check(await planningService.DiscoverAsync(unopened, token), "planning discovers a WO whose work route is not open");
    planningDb.ChangeTracker.Clear();
    var unopenedRow = await planningDb.PlanningSchedules.AsNoTracking()
        .SingleAsync(x => x.SourceScheduleId == 9003, token);
    Check(await planningService.PrepareAsync(unopenedRow.Id, session, token),
        "unopened WO still loads Rotor part information from WO detail");
    planningDb.ChangeTracker.Clear();
    unopenedRow = await planningDb.PlanningSchedules.AsNoTracking()
        .SingleAsync(x => x.SourceScheduleId == 9003, token);
    var unopenedParts = await planningDb.Database.SqlQuery<int>($"""
        SELECT count(*)::integer AS "Value" FROM planning_schedule_part_targets
        WHERE planning_schedule_id={unopenedRow.Id}
        """).SingleAsync(token);
    Check(unopenedRow.PreparationStatus == "WORK_NOT_OPENED" && unopenedRow.WorkOrderRefId == null &&
          unopenedParts == 1 && unopenedRow.NextRetryAt == null,
        "WORK_NOT_OPENED stages Rotor parts without creating a production WO or retry loop");
    var opened = unopened with { RouteCode = "ROUTE-OPEN", SourceUpdatedAt = now.AddMinutes(1) };
    Check(await planningService.DiscoverAsync(opened, token), "a later routeCode update requeues WORK_NOT_OPENED");
    planningDb.ChangeTracker.Clear();
    unopenedRow = await planningDb.PlanningSchedules.AsNoTracking()
        .SingleAsync(x => x.SourceScheduleId == 9003, token);
    Check(unopenedRow.PreparationStatus == "DISCOVERED" && await planningService.PrepareAsync(unopenedRow.Id, session, token),
        "opened route resumes normal preparation");
    planningDb.ChangeTracker.Clear();
    unopenedRow = await planningDb.PlanningSchedules.AsNoTracking()
        .SingleAsync(x => x.SourceScheduleId == 9003, token);
    Check(unopenedRow.PreparationStatus == "READY" && unopenedRow.WorkOrderRefId.HasValue,
        "route-opened WO reaches READY and creates the production WO");
}

await Seed("LOCAL-COMPLETION");
await SeedTargets("LOCAL-COMPLETION", ("PART-A", 2), ("PART-B", 1));
var partA1 = Request("LOCAL-COMPLETION", "local-a-1") with
    { Production = new("LOCAL-COMPLETION", "LOCAL-A-1", "PART-A", "PART A") };
await Send(partA1);
await Send(Request("LOCAL-COMPLETION", "local-a-2") with
    { Production = new("LOCAL-COMPLETION", "LOCAL-A-2", "PART-A", "PART A") });
await WithDb(async db => Check((await db.WorkOrderProcessSummaries.SingleAsync(
    x => x.WorkOrderRecord!.WorkOrderNumber == "LOCAL-COMPLETION", token)).Status == "ACTIVE",
    "one full Part No does not complete a process while another planned Part No is short"));
var finalPart = Request("LOCAL-COMPLETION", "local-b-1") with
    { Production = new("LOCAL-COMPLETION", "LOCAL-B-1", "PART-B", "PART B") };
await Send(finalPart);
await WithDb(async db => {
    var summary = await db.WorkOrderProcessSummaries.SingleAsync(
        x => x.WorkOrderRecord!.WorkOrderNumber == "LOCAL-COMPLETION", token);
    Check(summary.Status == "COMPLETED" && summary.CompletionSource == "LOCAL_PART_TARGETS_REACHED" &&
          summary.CompletedAt.HasValue && summary.PurgeAfter.HasValue,
        "all planned Part Nos complete the process from authoritative local progress");
    Check(summary.PurgeAfter - summary.CompletedAt >= TimeSpan.FromDays(89.99),
        "local completion starts the configured retention window");
});
Check((await Send(finalPart)).Duplicate, "retry of the completing event is idempotent");
try
{
    await Send(partA1 with
    {
        EventId = Guid.NewGuid(),
        ResultAt = DateTimeOffset.UtcNow,
        BalanceResult = new("FAIL", 1, null, null)
    });
    throw new Exception("Correction was accepted after WO completion");
}
catch (WorkOrderProcessFullException) { Console.WriteLine("PASS: completed WO/process rejects corrections and reports WO full"); }
await WithDb(async db => Check((await db.WorkOrderProcessSummaries.SingleAsync(
    x => x.WorkOrderRecord!.WorkOrderNumber == "LOCAL-COMPLETION", token)).Status == "COMPLETED",
    "rejected correction leaves completed status and retention unchanged"));
try
{
    await Send(Request("LOCAL-COMPLETION", "local-b-over") with
        { Production = new("LOCAL-COMPLETION", "LOCAL-B-OVER", "PART-B", "PART B") });
    throw new Exception("Part target overflow was accepted");
}
catch (WorkOrderProcessFullException) { Console.WriteLine("PASS: completed WO/process rejects all additional production"); }

await Seed("SHARED-WO");
var sharedWatch = Stopwatch.StartNew();
await Task.WhenAll(Enumerable.Range(0, 5).Select(async machineIndex =>
{
    for (var sequence = 0; sequence < 20; sequence++)
    {
        var i = machineIndex * 20 + sequence;
        await Send(Request("SHARED-WO", $"shared-{i}", $"SHARED-MC-{machineIndex}",
            $"00-11-22-33-55-{machineIndex:X2}") with
        {
            Production = new("SHARED-WO", $"SHARED-SN-{i}", "PART-A", "TEST PART")
        });
    }
}));
sharedWatch.Stop();
await WithDb(async db =>
{
    var summary = await db.WorkOrderProcessSummaries.SingleAsync(
        x => x.WorkOrderRecord!.WorkOrderNumber == "SHARED-WO" && x.ProcessType == ProductionProcesses.ActiveBalance, token);
    var workOrderId = await db.WorkOrders.Where(x => x.WorkOrderNumber == "SHARED-WO").Select(x => x.Id).SingleAsync(token);
    var projected = await db.Database.SqlQuery<int>($"""
        SELECT current_pass_qty AS "Value" FROM work_order_part_progress
        WHERE work_order_id={workOrderId} AND process=1 AND part_no='PART-A'
        """).SingleAsync(token);
    Check(summary.PassAttemptQty == 100 && summary.CurrentPassQty == 100,
        "five machines on one WO/process update atomic process counters without lost writes");
    Check(projected == 100, "parallel part progress uses the projection counter without history scans");
    Check(await db.ProductionResultEvents.CountAsync(x => x.WorkOrderRecord!.WorkOrderNumber == "SHARED-WO", token) == 100,
        "all parallel results are retained exactly once");
});
Console.WriteLine($"Shared WO/process: 100 results across 5 machines in {sharedWatch.Elapsed.TotalMilliseconds:F0} ms.");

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
    var summary = await db.ProductionHourlySummaries.SingleAsync(x => x.WorkOrderRecord.WorkOrderNumber == "CYCLE-VALIDATION", token);
    Check(summary.PassAttempts == 2 && summary.FailAttempts == 1,
        "valid, missing and negative cycle-time attempts still contribute to PASS/FAIL");
    Check(summary.CycleTimeTotalSeconds == 12.5m && summary.CycleTimeSamples == 1,
        "cycle-time aggregates exclude missing and negative samples");
    Check(await db.ProductionResultEvents.AnyAsync(x => x.WorkOrderRecord!.WorkOrderNumber == "CYCLE-VALIDATION" && x.CycleTimeSeconds < 0, token),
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
    Check(await db.ProductionDailySummaries.Where(x => x.WorkOrderRecord.WorkOrderNumber == "ARCHIVE-FIRST").SumAsync(x => x.PassAttempts, token) == 1, "archive preserves original production count");
    Check(await db.ProductionResultEvents.CountAsync(x => x.WorkOrderRecord!.WorkOrderNumber == "ARCHIVE-FIRST" && x.Disposition == "ARCHIVED_LATE", token) == 1, "result arriving during archive survives as archived-late evidence");
});
await Purge();
await WithDb(async db => Check(await db.ProductionDailySummaries.Where(x => x.WorkOrderRecord.WorkOrderNumber == "ARCHIVE-FIRST").SumAsync(x => x.PassAttempts, token) == 1, "repeated retention does not overwrite archived totals"));
await Seed("INGEST-FIRST");
await Send(Request("INGEST-FIRST", "ingest-original"));
await Expire("INGEST-FIRST");
try
{
    await Send(Request("INGEST-FIRST", "ingest-after-complete"));
    throw new Exception("Completed process accepted a new result");
}
catch (WorkOrderProcessFullException) { Console.WriteLine("PASS: completed process rejects ingestion before retention starts"); }
await Purge();
await WithDb(async db =>
{
    var archivedPass = await db.ProductionDailySummaries
        .Where(x => x.WorkOrderRecord.WorkOrderNumber == "INGEST-FIRST").SumAsync(x => x.PassAttempts, token);
    var rawRows = await db.ProductionResultEvents
        .CountAsync(x => x.WorkOrderRecord!.WorkOrderNumber == "INGEST-FIRST", token);
    Check(archivedPass == 1, $"retention archives only the accepted production result (actual {archivedPass})");
    Check(rawRows == 0, $"retention purges committed raw rows after summarizing them (remaining {rawRows})");
});
Check(ProductionConcurrency.IsRetryable(new DbUpdateException("wrapped", new PostgresException("deadlock", "ERROR", "ERROR", "40P01"))), "wrapped deadlocks are retryable");
Check(!ProductionConcurrency.IsRetryable(new PostgresException("unique", "ERROR", "ERROR", "23505")), "unique conflicts are not blindly retried");
await WithDb(async db => Check(await db.WorkOrderGroupMachines.Where(x => x.WorkOrderRecord.WorkOrderNumber == "DUPLICATES").SumAsync(x => x.PassQty, token) == 3,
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
    public void ArmArchiveGate() { ResetGate(); archiveGate = true; }
    public void ArmInsertGate() { ResetGate(); insertGate = true; }
    private void ResetGate() {
        Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) {
        if (command.CommandText.Contains("INSERT INTO production_hourly_summaries") && Failures > 0) {
            Failures--;
            throw new PostgresException("injected serialization failure", "ERROR", "ERROR", "40001");
        }
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }
    public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
        int result, CancellationToken cancellationToken = default) {
        if (archiveGate && command.CommandText.Contains("pg_advisory_xact_lock(741903")) {
            archiveGate = false;
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
        }
        return result;
    }
    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) {
        if (insertGate && command.CommandText.Contains("INSERT INTO production_result_events")) {
            insertGate = false;
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
        }
        return result;
    }
    public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
        DbDataReader result, CancellationToken cancellationToken = default) {
        if (archiveGate && command.CommandText.Contains("pg_advisory_xact_lock(741903")) {
            archiveGate = false;
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
        }
        return result;
    }
}

sealed class PlanningFakeHttpClientFactory : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(new PlanningFakeHandler())
        { BaseAddress = new Uri("http://planning.test/") };
}

sealed class PlanningFakeHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = """
            {"data":{"targetQty":1000,"modelName":"MODEL-PLANNED","items":[
              {"partNo":"4090104200","itemName":"FRAME","planQty":9999},
              {"partNo":"PART-X","itemName":"ROTOR ASSY MODEL F","planQty":3000},
              {"partNo":"PART-X","itemName":"ROTOR ASSY MODEL R","planQty":3000}
            ]}}
            """;
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });
    }
}

sealed class PlanningScheduleFakeHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = """
            {"data":[{"id":1,"scheduleNo":"SCH-1","moNumber":"WO-1","model":"MODEL-1",
              "targetQty":432.0,"collectionQty":414,"toProdQty":18,"lineCode":"AHF_01",
              "routeCode":"ROUTE-01","dpS_StartDate":"2026-12-08T16:00:00Z","updateDate":"2026-12-07T12:00:00Z"}],
             "pagination":{"hasNextPage":false}}
            """;
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });
    }
}
