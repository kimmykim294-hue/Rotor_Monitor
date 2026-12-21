using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.MES.Services;
using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Planning.Services;
using RotorMonitor.Api.Production.Services;
using Microsoft.Extensions.DependencyInjection;
using RotorMonitor.Api.Extensions;
using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using System.Text;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;


if (args is ["--outage-soak-72h"])
{
    await MesOutageSoak.RunAsync();
    return;
}

if (args.Contains("--check-ranking"))
{
    await RankingCheck.RunAsync();
    return;
}

if (args.Contains("--check-mes-responses"))
{
    var baselines = new (int F, int R, int Unknown, int Total, int ExtraF, int ExtraR)[]
    {
        (0,0,0,0,0,0), (0,0,2000,2000,1000,1000), (0,0,459,459,230,229),
        (0,0,459,2000,1000,1000), (0,0,1637,0,819,818), (1200,800,0,2000,0,0),
        (1200,100,700,2000,0,700), (100,1200,700,2000,700,0), (500,200,300,1000,0,300)
    };
    foreach (var b in baselines)
        if (RotorPartRules.EstimateSharedBaseline(b.F,b.R,b.Unknown,b.Total) != (b.ExtraF,b.ExtraR))
            throw new Exception($"Incorrect shared Twin baseline for {b}.");
    if (RotorPartRules.HasSharedQuota(3100,3100,RotorPartKind.Front,1550,1000) ||
        !RotorPartRules.HasSharedQuota(3100,3100,RotorPartKind.Rear,1550,1000) ||
        RotorPartRules.HasSharedQuota(3100,3100,RotorPartKind.Rear,1550,1550))
        throw new Exception("Shared Twin quota boundary failed.");
    Console.WriteLine("PASS: Shared Twin baseline and reservation limits.");
    (string Name, RotorPartKind Expected)[] parts =
    [
        ("ROTOR ASSY GFM0612VW-00JP5 (F)", RotorPartKind.Front),
        ("ROTOR ASSY GFM0612VW-00JP5 (R)", RotorPartKind.Rear),
        ("ROTOR ASSY (F)GFC0412DS-AA89", RotorPartKind.Front),
        ("ROTOR ASSY (R)GFC0412DS-AA89", RotorPartKind.Rear),
        ("ROTOR ASSY FFB0412GN-00JJ3", RotorPartKind.Single),
        ("ROTOR ASSY (F)MODEL (R)", RotorPartKind.Unknown)
    ];
    foreach (var (name, expected) in parts)
        if (RotorPartRules.Classify(name) != expected)
            throw new Exception($"Incorrect rotor side for {name}.");
    Console.WriteLine($"PASS: {parts.Length} rotor part naming cases.");
    const string accepted = """{"result":"OK","description":"OK"}""";
    (ModelProfileService.DeliveryResponse Reply, string Expected)[] cases =
    [
        (new(200, accepted, false), "SENT"),
        (new(200, """{"result":"OK","description":"N/A"}""", false), "SENT"),
        (new(400, """{"result":"OK","description":"N/A"}""", false), "UNVERIFIED"),
        (new(201, accepted, false), "UNVERIFIED"),
        (new(400, accepted, false), "UNVERIFIED"),
        (new(500, "", false), "UNVERIFIED"),
        (new(200, """{"result":"ERROR"}""", false), "UNVERIFIED"),
        (new(200, """{"result":"OK","description":"MO_HAS_FULL"}""", true), "MES_FULL"),
        (new(400, "LINE AND MODEL LOCKED - Rule of group accumulative failure triggered, 3 times in 1 Hours", false), "WAITING_MES_UNLOCK"),
        (new(200, """{"result":"ERROR","description":"Line and model locked - Rule of group accumulative failure triggered"}""", false), "WAITING_MES_UNLOCK"),
        (new(400, "LINE AND MODEL LOCKED - invalid configuration", false), "UNVERIFIED"),
        (new(400, """{"error":"FAIL:MO IS NOT INLINE OR CLOSED"}""", false), "WAITING_MES_UNLOCK"),
        (new(200, "fail:mo is not inline or closed", false), "WAITING_MES_UNLOCK"),
        (new(null, "timeout", false), "UNVERIFIED")
    ];
    foreach (var (reply, expected) in cases)
    {
        var actual = ModelProfileService.DeliveryState(reply);
        if (actual != expected)
            throw new Exception($"HTTP {reply.Status}: expected {expected}, got {actual}.");
    }
    Console.WriteLine($"PASS: {cases.Length} MES response cases.");
    return;
}

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var configuration = new ConfigurationBuilder().SetBasePath(Path.Combine(root, "Rotor_Monitor_Api"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", true).AddEnvironmentVariables().Build();
var connection = configuration.GetConnectionString("RotorMonitor")!;
var settings = new NpgsqlConnectionStringBuilder(connection);
if (settings.Host is not ("localhost" or "127.0.0.1")) throw new Exception("Integration writes are restricted to localhost.");
var dashboardLoad = args.Contains("--benchmark-daily-overview");
var extensionDemo = args is ["--extension-demo"];
var isolatedRetention = args.Contains("--check-startup") || args.Contains("--check-planning-flags") || args.Contains("--check-open-orders") || extensionDemo || dashboardLoad || args.Contains("--check-retention-isolated");
if (isolatedRetention)
{
    settings.Database = "retention_audit_" + Guid.NewGuid().ToString("N");
    connection = settings.ConnectionString;
}
await using var isolatedDatabase = isolatedRetention ? new IsolatedRetentionDatabase(connection) : null;
var clock = TimeProvider.System;
var policy = Options.Create(new RetentionOptions { BatchSize = 2, MaxBatchesPerRun = 20, ArchiveChunkSize=2, ArchiveStartHour=0, ArchiveEndHour=24, ArchiveBatchDelayMs=0 });
RotorMonitorDbContext Context(DbCommandInterceptor? interceptor = null)
{
    var builder = new DbContextOptionsBuilder<RotorMonitorDbContext>().UseNpgsql(connection);
    if (interceptor != null) builder.AddInterceptors(interceptor);
    return new(builder.Options);
}
RetentionMaintenanceService Service(RotorMonitorDbContext context) => new(context, policy,
    Options.Create(new TimeOptions()), clock, NullLogger<RetentionMaintenanceService>.Instance);
ProductionResultService Ingestion(RotorMonitorDbContext context) => new(context,
    new ShiftResolver(Options.Create(new ShiftScheduleOptions()),Options.Create(new TimeOptions())),
    new MachineRegistrationService(context,clock),new MachineProductionHistoryService(context),
    new MachineActivityTimelineService(context,clock),new ProductionHourlySummaryService(context,Options.Create(new TimeOptions())),
    new OperatorHourlySummaryService(context,Options.Create(new TimeOptions())),
    new ProductionIssueService(context),new WorkOrderAutoProvisionService(context,null!,clock),null!,policy,
    Options.Create(new PlanningOptions()),clock,
    new PerformanceMetrics(),NullLogger<ProductionResultService>.Instance);
PlanningPreparationService Planning(RotorMonitorDbContext context) => new(context,null!,clock,
    Options.Create(new PlanningOptions()),NullLogger<PlanningPreparationService>.Instance);
if (args.Contains("--check-startup"))
{
    var config = new ConfigurationBuilder().AddConfiguration(configuration).AddInMemoryCollection(
        new Dictionary<string,string?> {
            ["ConnectionStrings:RotorMonitor"] = connection,
            ["Performance:WarmOverviewOnStartup"] = "false",
            ["DataProtection:KeyRingPath"] = Path.Combine(AppContext.BaseDirectory, "test-keyring")
        }).Build();
    var services = new ServiceCollection();
    services.AddLogging();
    services.AddSingleton<IConfiguration>(config);
    services.AddRotorMonitorApi(config);
    await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    var startup = provider.GetRequiredService<StartupReadiness>();
    await startup.StartAsync(default);
    try
    {
        await Task.Delay(1200);
        if (startup.Ready.IsCompleted) throw new Exception("Startup admitted traffic before schema migration.");
        await using var ctx = Context();
        await ctx.Database.MigrateAsync();
        await startup.Ready.WaitAsync(TimeSpan.FromSeconds(45));
        await using var scope = provider.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
        var health = await MesDeliveryHealth.ReadAsync(request, clock.GetUtcNow(), default);
        if (health.WaitingUnlock != 0) throw new Exception("Unexpected holds");
        await provider.GetRequiredService<SystemJobMonitor>().StartedAsync("startup-test","test",default);
        using var audit = ActivatorUtilities.CreateInstance<MesYieldAuditWorker>(provider);
        await audit.StartAsync(default);
        for (var n=0; n<100; n++)
        {
            if (await ctx.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS(SELECT FROM system_job_status WHERE job_name='mes-yield-audit' AND status='HEALTHY') AS "Value"
                """).SingleAsync()) break;
            if (n == 99) throw new Exception("Audit did not complete.");
            await Task.Delay(100);
        }
        await audit.StopAsync(default);
        Console.WriteLine("PASS: idle yield audit completed.");
        var metrics = JsonSerializer.SerializeToElement(provider.GetRequiredService<PerformanceMetrics>().Snapshot())
            .GetProperty("database").GetProperty("connections");
        foreach (var pool in new[] { "requests", "workers" })
            if (metrics.GetProperty(pool).GetProperty("opened").GetInt64() == 0)
                throw new Exception("No opens in " + pool);
        Console.WriteLine("PASS: readiness held until migration, separate worker and request pools, empty queue health.");
    }
    finally { await startup.StopAsync(default); }
    return;
}
if (args.Contains("--check-planning-flags"))
{
    await using var ctx = Context();
    await ctx.Database.MigrateAsync();
    using var fake = new ScheduleTestHandler();
    var opts = Options.Create(new PlanningOptions());
    var api = new PlanningApiClient(fake.CreateClient("Planning"),opts,NullLogger<PlanningApiClient>.Instance);
    var prep = new PlanningPreparationService(ctx,fake,clock,opts,NullLogger<PlanningPreparationService>.Instance);
    var store = new MesSessionStore(ctx, fake, new EphemeralDataProtectionProvider(), clock);
    var sync = new PlanningSyncService(ctx, api, prep, store, clock, NullLogger<PlanningSyncService>.Instance);
    await ctx.Database.ExecuteSqlRawAsync("""
        INSERT INTO planning_sync_runs(sync_type,slot_key,from_date,to_date,status,started_at,heartbeat_at)
        VALUES ('FULL','dead',now(),now()+interval '1 day','RUNNING',now()-interval '1 hour',NULL),
               ('FULL','live',now(),now()+interval '1 day','RUNNING',now()-interval '1 hour',now());
        """);
    foreach (var slot in new[] { "dead","live" })
        await sync.RunAsync("FULL", slot, clock.GetUtcNow(), clock.GetUtcNow().AddDays(1), default);
    var recovered = await ctx.Database.SqlQueryRaw<int>("""
        SELECT count(*)::integer AS "Value" FROM planning_sync_runs WHERE
        (slot_key='dead' AND status='AUTH_REQUIRED' AND owner_id IS NOT NULL)
        OR (slot_key='live' AND status='RUNNING' AND owner_id IS NULL)
        """).SingleAsync();
    if (recovered != 2) throw new Exception("Planning recovery stole a live slot or missed an expired one.");
    Console.WriteLine("PASS: interrupted planning slot recovered, live owner protected, login policy unchanged.");
    var session = new StoredMesSession(null!,default,"test");
    var now = clock.GetUtcNow();
    async Task Expect(string state, int calls)
    {
        var row = await ctx.PlanningSchedules.AsNoTracking().SingleAsync();
        if (row.PreparationStatus != state || fake.Details != calls || !row.PartTargetsReady || row.TargetQtySnapshot != 10 ||
            (state != "READY" && (row.ReadyForProduction || row.ReadyForMesDelivery || row.NextRetryAt != null)))
            throw new Exception($"Expected {state}/{calls}, got {row.PreparationStatus}/{fake.Details} {row.LastError}");
    }
    foreach (var days in new[] {3,7,14})
        await prep.DiscoverAsync((await api.GetSchedulesAsync(now,now.AddDays(days),"test",default)).Single(),default);
    var pending = (await api.GetByWorkOrderAsync("WO1","test",default)).Single();
    await prep.UpsertAndPrepareAsync(pending,session,default);
    await prep.PrepareAsync(await ctx.PlanningSchedules.Select(x=>x.Id).SingleAsync(),session,default);
    await Expect("WORK_NOT_OPENED",1);
    if (await ctx.WorkOrders.AnyAsync() || await ctx.Database.SqlQueryRaw<int>("""SELECT plan_qty AS "Value" FROM planning_schedule_part_targets""").SingleAsync()!=10)
        throw new Exception("Unopened WO must stage parts without activation.");
    fake.Flag = "\u751F\u7522\u4E2D--In production";
    fake.Route = null;
    var active = (await api.GetByWorkOrderAsync("WO1","test",default)).Single();
    await prep.UpsertAndPrepareAsync(active,session,default);
    await prep.UpsertAndPrepareAsync(active,session,default);
    await Expect("READY",2);
    fake.Flag = "\u66AB\u505C\u4E2D--Pause";
    var pause = (await api.GetByWorkOrderAsync("WO1","test",default)).Single();
    if (pause.Flag != ScheduleFlag.Paused) throw new Exception("Pause not recognized.");
    await prep.UpsertAndPrepareAsync(pause,session,default);
    await prep.UpsertAndPrepareAsync(pause,session,default);
    await Expect("PAUSED",3);
    await prep.UpsertAndPrepareAsync(active,session,default);
    await Expect("READY",4);
    fake.Flag = "Close";
    await prep.UpsertAndPrepareAsync((await api.GetByWorkOrderAsync("WO1","test",default)).Single(),session,default);
    await Expect("CLOSED",5);
    fake.Flag = null;
    await prep.DiscoverAsync((await api.GetSchedulesAsync(now,now.AddDays(1),"test",default)).Single(),default);
    await prep.PrepareAsync(await ctx.PlanningSchedules.Select(x=>x.Id).SingleAsync(),session,default);
    await Expect("READY",6);
    ctx.ChangeTracker.Clear();
    var fallback = await ctx.PlanningSchedules.SingleAsync();
    fallback.SourceType = "MACHINE_FALLBACK";
    fallback.SourceScheduleId = -fallback.WorkOrderRefId!.Value;
    fallback.Flag = null;
    fallback.PreparationStatus = "WORK_NOT_OPENED";
    ctx.PlanningScheduleReceipts.Add(new() {
        SourceScheduleId = active.SourceScheduleId, WorkOrderNumber = active.WorkOrderNumber,
        WorkOrderRefId = fallback.WorkOrderRefId, SourceUpdatedAt = active.SourceUpdatedAt,
        ClosedAt = now, PurgeAfter = now.AddDays(10), RevisionFingerprint = PlanningRevisionFingerprint.Create(active)
    });
    await ctx.SaveChangesAsync();
    await prep.UpsertAndPrepareAsync(active,session,default);
    var refreshed = await ctx.PlanningSchedules.AsNoTracking().SingleAsync();
    if (refreshed.Flag != ScheduleFlag.InProduction || refreshed.SourceType != "MACHINE_FALLBACK" ||
        fake.Details != 6 || !await ctx.PlanningScheduleReceipts.AnyAsync())
        throw new Exception("Consumed WO must refresh its flag without reactivating Planning.");

    Console.WriteLine("PASS: schedule flags, manual search, worker gating, transitions and detail call counts.");
    return;
}

if (args.Contains("--check-open-orders"))
{
    await using var ctx = Context();
    await ctx.Database.MigrateAsync();
    var instant = clock.GetUtcNow();
    var process = ProductionProcesses.ActiveBalance;
    for (var n=0; n<26; n++)
    {
        var order = new WorkOrder { WorkOrderNumber=$"JOB-{n}", Model="M1", TargetQty=100, CreatedAt=instant, UpdatedAt=instant };
        ctx.WorkOrderProcessSummaries.Add(new() { WorkOrderRecord=order, ProcessType=process,
            Status=n==25?"COMPLETED":"ACTIVE", LastResultAt=instant.AddMinutes(-n), UpdatedAt=instant });
        if (n<8 || n==25)
            ctx.MachineStates.Add(new() { CurrentWorkOrderRecord=order,
                Machine=new Machine { MachineId=$"MC-{n}", MachineName=$"Machine {n}", ProcessType=process,
                    IsActive=n!=0, // MC-0 reports live production despite the inactive master flag.
                    FirstSeenAt=instant, LastSeenAt=instant, CreatedAt=instant, UpdatedAt=instant },
                Status=n switch { 1=>"STANDBY", 2=>"CALCULATE", 3=>"MAINTENANCE", 4=>"ERROR", _=>"RUN" }, LastHeartbeatAt=n==7?instant.AddHours(-1):instant,
                LastProductionSentAt=instant.AddMinutes(n==6?-40:-n), UpdatedAt=instant });
    }
    foreach (var state in ctx.MachineStates.Local.ToArray())
    {
        var machineTime = state.Machine.MachineId == "MC-7" ? instant.AddYears(543) : instant.AddHours(-2);
        var receipt = state.Machine.MachineId == "MC-7" ? instant.AddDays(-43) : state.LastProductionSentAt!.Value;
        ctx.WorkOrderProcessSummaries.Local.Single(x => x.WorkOrderRecord == state.CurrentWorkOrderRecord).LastResultAt = machineTime;
        ctx.ProductionResultEvents.Add(new ProductionResultEvent {
            EventId=Guid.NewGuid(), Machine=state.Machine, WorkOrderRecord=state.CurrentWorkOrderRecord,
            ProcessType=process, ResultAt=machineTime, ReceivedAt=receipt, Result="PASS", AttemptNo=1,
            SerialNumber="SN-"+state.Machine.MachineId
        });
    }
    await ctx.SaveChangesAsync();
    await ctx.Database.ExecuteSqlRawAsync("""
        INSERT INTO work_order_part_targets(work_order_id,part_no,first_result_at)
        SELECT "Id",'PART-A',now() FROM work_orders WHERE "WorkOrderNumber"='JOB-0'
        """);
    using var memory = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
    var dashboardTest = new DashboardQueryService(ctx,memory,clock,Options.Create(new TimeOptions()));
    JsonElement Json(object payload) => JsonSerializer.SerializeToElement(payload, JsonSerializerOptions.Web);
    var preview = Json(await dashboardTest.GetOverviewAsync(default,1,process));
    if (preview.GetProperty("runningWorkOrders").GetArrayLength()!=5 || preview.GetProperty("runningWorkOrderCount").GetInt32()!=6 ||
        preview.GetProperty("openWorkOrderCount").GetInt32()!=25) throw new Exception("Preview scope failed");
    async Task<JsonElement> List(string filter,string? term=null,int page=1,string? job=null) =>
        Json(await dashboardTest.GetOpenOrdersAsync(process,filter,term,page,job,default));
    var runningRows = (await List("running")).GetProperty("items");
    if (!runningRows.EnumerateArray().Select(x=>x.GetProperty("workOrder").GetString())
            .SequenceEqual(Enumerable.Range(0,6).Select(n=>$"JOB-{n}")) ||
        !preview.GetProperty("runningWorkOrders").EnumerateArray().Select(x=>x.GetProperty("workOrder").GetString())
            .SequenceEqual(runningRows.EnumerateArray().Take(5).Select(x=>x.GetProperty("workOrder").GetString())) ||
        (await List("all",job:"JOB-4")).GetProperty("machines")[0].GetProperty("status").GetString()!="ERROR")
        throw new Exception("Recent production must survive machine status changes and preserve actual status.");
    await ctx.MachineStates.Where(m=>m.Machine.MachineId=="MC-4").ExecuteUpdateAsync(q=>q.SetProperty(m=>m.Status,"OFFLINE"));
    if ((await List("offline","MC-4")).GetProperty("offline").GetInt32()!=1)
        throw new Exception("Offline machine counted as active despite explicit offline heartbeat.");
    await ctx.MachineStates.Where(m=>m.Machine.MachineId=="MC-4")
        .ExecuteUpdateAsync(q=>q.SetProperty(m=>m.Status,"ERROR"));
    Console.WriteLine("PASS: recent online production across all six statuses, detail and top five.");
    var firstRows = (await List("all")).GetProperty("items");
    var offlineRow = (await List("offline")).GetProperty("items")[0];
    if (firstRows[0].GetProperty("workOrder").GetString() != "JOB-0" ||
        (firstRows[0].GetProperty("lastResultAt").GetDateTimeOffset() - instant).Duration() > TimeSpan.FromMilliseconds(1) ||
        offlineRow.GetProperty("workOrder").GetString() != "JOB-7" ||
        (offlineRow.GetProperty("lastResultAt").GetDateTimeOffset() - instant.AddDays(-43)).Duration() > TimeSpan.FromMilliseconds(1) ||
        firstRows[8].GetProperty("lastResultAt").ValueKind != JsonValueKind.Null)
        throw new Exception("Expected server receipt order despite delayed and Buddhist-year machine times.");
    Console.WriteLine("PASS: receipt timestamps for delayed, Buddhist-year and missing machine history.");
    var second = await List("all",page:2);
    if (second.GetProperty("items").GetArrayLength()!=5 || second.GetProperty("offline").GetInt32()!=18 ||
        (await List("idle")).GetProperty("items")[0].GetProperty("workOrder").GetString()!="JOB-6" ||
        (await List("running","part-a")).GetProperty("total").GetInt32()!=1 ||
        (await List("all","mc-7")).GetProperty("offline").GetInt32()!=1 ||
        (await List("all",job:"JOB-0")).GetProperty("machines").GetArrayLength()!=1 ||
        !(await List("all",job:"JOB-25")).GetProperty("closed").GetBoolean()) throw new Exception("Open WO query failed");
    Console.WriteLine("PASS: preview, heartbeat, pagination, status, search, machine detail and closed WO.");
    await OpenOrderClosureCheck.RunAsync(ctx,Service(ctx),process);
    return;
}
if (extensionDemo)
{
    await ExtensionDemo.RunAsync(connection, Ingestion);
    return;
}
if (args.Contains("--check-angle-trends"))
{
    await using var context = Context();
    await using var transaction = await context.Database.BeginTransactionAsync();
    await context.Database.ExecuteSqlRawAsync("""
        CREATE TEMP TABLE machines ("Id" bigint, "MachineId" text);
        CREATE TEMP TABLE production_result_events ("Id" bigint, "MachineRefId" bigint,
            "ProcessType" smallint, "Disposition" smallint, "ResultAt" timestamptz);
        CREATE TEMP TABLE balance_result_details ("ProductionResultEventId" bigint,
            "Ang" numeric, "P1_Phase" numeric, "P2_Phase" numeric, "ST_Phase" numeric, "Gav" numeric);
        INSERT INTO pg_temp.machines VALUES (1,'ANGLE');
        INSERT INTO pg_temp.production_result_events
            SELECT i,1,1,1,timestamptz '2026-01-01 01:00+00' FROM generate_series(1,3) i;
        INSERT INTO pg_temp.balance_result_details VALUES
            (1,359,90,350,-10,359),(2,1,270,10,0,1),(3,null,null,null,null,null);
        """);
    var service = new DashboardQueryService(context, null!, clock, Options.Create(new TimeOptions()));
    foreach (var bucket in new[] { "hour", "day" })
    foreach (var (parameter, expected) in new (string, decimal?)[]
        { ("Ang", 0), ("P1_Phase", null), ("P2_Phase", 0), ("ST_Phase", 355), ("Gav", 180) })
    {
        var start = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var trend = await service.GetParameterTrendAsync("ANGLE", new ParameterTrendParameters
        {
            Parameter = parameter, Bucket = bucket, From = start, To = start.AddHours(2),
            ProcessType = ProductionProcesses.ActiveBalance
        }, CancellationToken.None);
        var point = JsonSerializer.SerializeToElement(trend).GetProperty("items").EnumerateArray().Single();
        if (point.GetProperty("Average").Deserialize<decimal?>() != expected || point.GetProperty("Samples").GetInt32() != 2)
            throw new Exception($"Incorrect {parameter} {bucket} trend: {point}");
    }
    await transaction.RollbackAsync();
    Console.WriteLine("PASS: hourly and daily angle trends and Gav.");
    return;
}
if (args.Contains("--check-mes-flow"))
{
    if (args.Contains("--crash-sender"))
        await MesFlowCheck.RunSenderAsync(settings);
    else
        await MesFlowCheck.RunAsync(settings, Ingestion);
    return;
}
await using var db = Context();
if (isolatedRetention) await db.Database.MigrateAsync();
if (dashboardLoad)
{
    await DailyOverviewBenchmark.RunAsync(db, () => Context());
    return;
}
if (args.Contains("--inspect-test-send"))
{
    var result = await db.ProductionResultEvents.AsNoTracking().Include(x => x.WorkOrderRecord)
        .Include(x => x.BalanceDetails).Where(x => x.SerialNumber == "TEST-DS1-20261208")
        .OrderByDescending(x => x.Id).FirstAsync();
    var destination = await db.Database.SqlQuery<string>($"""
        SELECT destination::text AS "Value" FROM mes_delivery WHERE result_id={result.Id}
        """).SingleAsync();
    Console.WriteLine(JsonSerializer.Serialize(new {
        result.SerialNumber, result.WorkOrderRecord!.WorkOrderNumber, result.WorkOrderRecord.Model,
        result.OperatorId, result.Result, result.CycleTimeSeconds,
        measurements = result.BalanceDetails == null ? null : new {
            result.BalanceDetails.P1Mass, result.BalanceDetails.P1Phase,
            result.BalanceDetails.P2Mass, result.BalanceDetails.P2Phase,
            result.BalanceDetails.StMass, result.BalanceDetails.StPhase,
            result.BalanceDetails.RpmRef
        }, destination
    }));
    return;
}
if (args.Contains("--reconcile-mes-na"))
{
    await using var transaction = await db.Database.BeginTransactionAsync();
    var acceptedDetail = """HTTP 200: {"result":"OK","description":"N/A"}""";
    var acceptedBody = """{"result":"OK","description":"N/A"}""";
    var candidates = await db.Database.SqlQuery<long>($"""
        SELECT result_id AS "Value" FROM mes_delivery
        WHERE state=mes_delivery_state_code('UNVERIFIED') AND
            detail IN ({acceptedDetail}, {acceptedBody})
        FOR UPDATE
        """).ToListAsync();
    Console.WriteLine($"Matching accepted MES responses: {candidates.Count}. Result IDs: {string.Join(", ", candidates)}");
    if (args.Contains("--apply") && candidates.Count > 0)
    {
        var ids = candidates.ToArray();
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery SET state=mes_delivery_state_code('SENT'),updated_at=now()
            WHERE result_id = ANY({ids}) AND state=mes_delivery_state_code('UNVERIFIED')
            """);
        Console.WriteLine($"Updated to SENT: {changed}");
        await transaction.CommitAsync();
    }
    else await transaction.RollbackAsync();
    return;
}
if (args.Contains("--inspect-mes-leases"))
{
    var leases = await db.MesSessionLeases.AsNoTracking().OrderByDescending(x => x.CreatedAt).Take(10)
        .Select(x => new { x.Id, x.CreatedAt, x.ExpiresAt, x.RevokedAt, x.LastUsedAt }).ToListAsync();
    Console.WriteLine(JsonSerializer.Serialize(new { now = DateTimeOffset.UtcNow, leases }));
    var keyDirectory = Path.Combine(root, "Rotor_Monitor_Api", "bin", "Debug", "net9.0", "DataProtection-Keys");
    var protection = DataProtectionProvider.Create(new DirectoryInfo(keyDirectory), builder => builder.SetApplicationName("RotorMonitor"));
    var protector = protection.CreateProtector("RotorMonitor.MesSession.v1");
    var readable = await new MesSessionStore(db, null!, protection, TimeProvider.System).GetLatestActiveAsync(default);
    Console.WriteLine($"Worker session lookup: {(readable is null ? "missing" : "available")}");
    foreach (var lease in await db.MesSessionLeases.AsNoTracking().Where(x => x.RevokedAt == null).ToListAsync())
    {
        try
        {
            using var json = JsonDocument.Parse(protector.Unprotect(lease.ProtectedSession));
            var stored = json.RootElement;
            Console.WriteLine(JsonSerializer.Serialize(new {
                lease.Id, decryptable = true,
                details = stored.TryGetProperty("session", out var sessionNode)
                    ? new { active = sessionNode.Deserialize<MesSession>()!.IsActive,
                        expiry = sessionNode.Deserialize<MesSession>()!.ExpiresAt } : null,
                hasToken = stored.TryGetProperty("accessToken", out var access) && !string.IsNullOrWhiteSpace(access.GetString()),
                tokenExpiry = stored.TryGetProperty("accessTokenExpiresAt", out var expiry) ? expiry.ToString() : null
            }));
        }
        catch (CryptographicException) { Console.WriteLine($"Lease {lease.Id}: cannot decrypt with current API key ring."); }
    }
    return;
}
if (args.Contains("--check-delivery-queue"))
{
    await using var tx = await db.Database.BeginTransactionAsync();
    await db.Database.ExecuteSqlRawAsync("CREATE TEMP TABLE mes_delivery(result_id bigint PRIMARY KEY,state text);");
    await db.Database.ExecuteSqlRawAsync("INSERT INTO mes_delivery VALUES(1,'QUEUED'),(2,'QUEUED'),(3,'EXCLUDED_NG')");
    var claimed = await db.Database.ExecuteSqlRawAsync("""
        UPDATE mes_delivery SET state='SENDING' WHERE result_id IN
        (SELECT result_id FROM mes_delivery WHERE state='QUEUED' FOR UPDATE SKIP LOCKED)
        """);
    if (claimed != 2 || ModelProfileService.DeliveryState(new(200,"{\"result\":\"OK\",\"description\":\"MO_HAS_FULL\"}",true)) != "MES_FULL" ||
        ModelProfileService.DeliveryState(new(null,"timeout",false)) != "UNVERIFIED" ||
        ModelProfileService.DeliveryState(new(200,"{\"result\":\"OK\",\"description\":\"OK\"}",false)) != "SENT")
        throw new Exception("Delivery queue state check failed.");
    await tx.RollbackAsync();
    Console.WriteLine("PASS: queue eligibility and MES outcome handling.");
    return;
}
if (args.Contains("--check-twin-quota"))
{
    var wo = "QUOTA_TEST_" + Guid.NewGuid().ToString("N");
    try
    {
        var history = new VerifiedRotorHistory(wo, "front", "rear", ["historical-f"], ["historical-r"]);
        await new RotorQuotaService(db).InitializeAsync(history, 3, 3, 3, "integration-test", default);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> TryReserve(RotorPartKind side)
        {
            await using var contender = Context();
            await gate.Task;
            try
            {
                await new RotorQuotaService(contender).ReserveAsync(wo, side.ToString(), side, default);
                return true;
            }
            catch (ModelProfileException ex) when (ex.StatusCode == 409) { return false; }
        }
        var contenders = new[] { TryReserve(RotorPartKind.Front), TryReserve(RotorPartKind.Rear) };
        gate.SetResult();
        var wins = await Task.WhenAll(contenders);
        if (wins.Count(x => x) != 1) throw new Exception("Expected exactly one reservation for the odd piece.");
        Console.WriteLine("PASS: concurrent F/R requests reserve the last WO piece exactly once.");
        if (isolatedRetention)
        {
            var shared = wo + "_estimated";
            var quota = new RotorQuotaService(db);
            await quota.InitializeAsync(new(shared, "", "", [], []), 3100, 3100, 3100,
                "integration-test", default, ["old-barcode"], 3098);
            async Task ExpectBlocked(string barcode, RotorPartKind side)
            {
                try { await quota.ReserveAsync(shared, barcode, side, default); }
                catch (ModelProfileException ex) when (ex.StatusCode == 409) { return; }
                throw new Exception($"Unexpected reservation for {barcode}.");
            }
            await ExpectBlocked("old-barcode", RotorPartKind.Front);
            await quota.ReserveAsync(shared, "last-f", RotorPartKind.Front, default);
            await ExpectBlocked("extra-f", RotorPartKind.Front);
            await quota.ReserveAsync(shared, "last-r", RotorPartKind.Rear, default);
            await ExpectBlocked("extra-r", RotorPartKind.Rear);
            Console.WriteLine("PASS: estimated baseline protects old barcodes and leaves one piece per side.");
        }
    }
    finally
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM rotor_quota_piece WHERE wo={wo}");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM rotor_quota WHERE wo={wo}");
    }
    return;
}
Console.WriteLine("Preview: " + JsonSerializer.Serialize(await Service(db).PreviewAsync(default)));
if (args.Contains("--run-maintenance"))
{
    Console.WriteLine("Maintenance: " + JsonSerializer.Serialize(await Service(db).RunOnceAsync(default)));
    Console.WriteLine("After: " + JsonSerializer.Serialize(await Service(db).PreviewAsync(default)));
    return;
}
if (!isolatedRetention && !args.Contains("--allow-test-writes")) return;
var prefix = "RETENTION_TEST_" + Guid.NewGuid().ToString("N");
var machineIds = new List<long>();
var orderIds = new List<long>();
var leaseIds = new List<long>();
var checks = new List<string>();
void Check(bool condition, string description)
{
    if (!condition) throw new Exception("FAILED: " + description);
    checks.Add(description);
    Console.WriteLine("PASS: " + description);
}
async Task<Dictionary<string, string>> Fingerprints()
{
    var tables = await db.Database.SqlQueryRaw<string>("""
        SELECT tablename::text AS "Value" FROM pg_tables WHERE schemaname='public'
        AND tablename NOT IN ('__EFMigrationsHistory','work_order_group_backfill') ORDER BY tablename
        """).ToListAsync();
    var values = new Dictionary<string, string>();
    foreach (var table in tables)
    {
        if (table.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_'))) throw new Exception("Unexpected table identifier.");
#pragma warning disable EF1002 // Identifier comes from pg_tables and is restricted to ASCII identifiers above.
        values[table] = await db.Database.SqlQueryRaw<string>(
            $"SELECT md5(coalesce(string_agg(to_jsonb(t)::text,'|' ORDER BY to_jsonb(t)::text),'')) AS \"Value\" FROM \"{table}\" t").SingleAsync();
#pragma warning restore EF1002
    }
    return values;
}
var before = await Fingerprints();
async Task<WorkOrder> Order(string suffix, DateTimeOffset completed)
{
    var wo = new WorkOrder { WorkOrderNumber=prefix+suffix, Model="TEST", TargetQty=100,
        Status="COMPLETED", CompletedAt=completed, PurgeAfter=completed.AddDays(90),
        FirstResultAt=completed.AddDays(-1), LastResultAt=completed, CreatedAt=completed, UpdatedAt=completed };
    db.WorkOrders.Add(wo); await db.SaveChangesAsync(); orderIds.Add(wo.Id); return wo;
}
async Task<WorkOrderProcessSummary> Summary(WorkOrder wo, string process, string status="COMPLETED")
{
    var item = new WorkOrderProcessSummary { WorkOrderRefId=wo.Id, ProcessType=process,
        Status=status,CompletedAt=wo.CompletedAt,PurgeAfter=wo.PurgeAfter,FirstResultAt=wo.FirstResultAt,
        LastResultAt=wo.LastResultAt,UpdatedAt=clock.GetUtcNow(), CurrentPassQty=1,CurrentFailQty=1,
        CurrentTestFailQty=1,PassAttemptQty=2,FailAttemptQty=1,TestFailAttemptQty=1 };
    db.WorkOrderProcessSummaries.Add(item); await db.SaveChangesAsync(); return item;
}
async Task Drain(Func<Task<RetentionBatch>> batch)
{
    for(var i=0;i<100;i++) { var result=await batch(); if(result.Finished)return;
        if(!result.Progress)throw new Exception("Blocked: "+result.BlockedReason); }
    throw new Exception("Retention did not finish within 100 batches.");
}
try
{
    var now=clock.GetUtcNow();
    var old=now.AddDays(-100);
    var balance=ProductionProcesses.ActiveBalance;
    var insert=ProductionProcesses.AutoInsertMagnetRubber;
    var revisionWo=prefix+"_PLAN_REVISION";
    var revisionId=Math.Abs(BitConverter.ToInt64(Guid.NewGuid().ToByteArray(),0));
    var originalPlan=new PlanningScheduleSource(revisionId,"TEST",revisionWo,"MODEL-A",0,"AMF-01",null,
        now.AddDays(-70),null,now.AddDays(-80),ScheduleFlag.InProduction);
    db.PlanningScheduleReceipts.Add(new(){SourceScheduleId=revisionId,WorkOrderNumber=revisionWo,
        Outcome=PlanningScheduleReceiptOutcomes.ExpiredUnused,
        RevisionFingerprint=PlanningRevisionFingerprint.Create(originalPlan),
        SourceUpdatedAt=originalPlan.SourceUpdatedAt,ClosedAt=now.AddDays(-10),PurgeAfter=now.AddDays(80)});
    await db.SaveChangesAsync();
    Check(!await Planning(db).DiscoverAsync(originalPlan,default) &&
        !await db.PlanningSchedules.AnyAsync(x=>x.WorkOrderNumber==revisionWo),
        "An unchanged expired planning revision cannot recreate its schedule");
    var movedPlan=originalPlan with { DpsStartDate=now.AddDays(7),SourceUpdatedAt=now };
    Check(await Planning(db).DiscoverAsync(movedPlan,default) &&
        !await db.PlanningScheduleReceipts.AnyAsync(x=>x.WorkOrderNumber==revisionWo) &&
        await db.PlanningSchedules.AnyAsync(x=>x.WorkOrderNumber==revisionWo && x.PreparationStatus=="DISCOVERED"),
        "A newer rescheduled planning revision reactivates an expired unused WO");
    await db.PlanningSchedules.Where(x=>x.WorkOrderNumber==revisionWo).ExecuteUpdateAsync(s=>s
        .SetProperty(x=>x.PreparationStatus,"EXPIRED_UNUSED").SetProperty(x=>x.ExpiredAt,now));
    var movedAgain=movedPlan with { DpsStartDate=now.AddDays(10),SourceUpdatedAt=now.AddMinutes(1) };
    Check(await Planning(db).DiscoverAsync(movedAgain,default) &&
        await db.PlanningSchedules.AnyAsync(x=>x.WorkOrderNumber==revisionWo &&
            x.PreparationStatus=="DISCOVERED" && x.ExpiredAt==null),
        "A newer planning revision safely reopens an expired schedule before cleanup");
    await db.PlanningSchedules.Where(x=>x.WorkOrderNumber==revisionWo).ExecuteDeleteAsync();
    db.PlanningScheduleReceipts.Add(new(){SourceScheduleId=revisionId,WorkOrderNumber=revisionWo,
        Outcome=PlanningScheduleReceiptOutcomes.Consumed,
        RevisionFingerprint=PlanningRevisionFingerprint.Create(movedAgain),SourceUpdatedAt=movedAgain.SourceUpdatedAt,
        ClosedAt=now,PurgeAfter=now.AddDays(90)});
    await db.SaveChangesAsync();
    var afterConsumed=movedAgain with { DpsStartDate=now.AddDays(20),SourceUpdatedAt=now.AddDays(1) };
    Check(!await Planning(db).DiscoverAsync(afterConsumed,default) &&
        !await db.PlanningSchedules.AnyAsync(x=>x.WorkOrderNumber==revisionWo),
        "A consumed planning WO cannot be reopened by a later planning sync");
    await db.PlanningScheduleReceipts.Where(x=>x.WorkOrderNumber==revisionWo).ExecuteDeleteAsync();
    var mac=Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
    var machine=new Machine { MachineId=mac,MachineName=prefix,MacAddress=mac,IsActive=false,
        CreatedAt=old,UpdatedAt=old,FirstSeenAt=old,LastSeenAt=old };
    db.Machines.Add(machine);await db.SaveChangesAsync();machineIds.Add(machine.Id);
    var wo=await Order("_90",old);
    var summary=await Summary(wo,balance);
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO work_order_part_targets(work_order_id,part_no,plan_qty,first_result_at,resolved_at,lookup_status)
        VALUES ({wo.Id},{"PART-FRONT"},100,{old},{old},{(short)2}),
               ({wo.Id},{"PART-REAR"},120,{old},{old},{(short)2})
        """);
    var ids=new List<long>();
    foreach(var item in new[]{("A","PASS",1),("A","FAIL",2),("B","PASS",1),("C","NG",1)})
    {
        var result=new ProductionResultEvent { EventId=Guid.NewGuid(),MachineRefId=machine.Id,WorkOrderRefId=wo.Id,
            ProcessType=balance,SerialNumber=item.Item1,Result=item.Item2,AttemptNo=item.Item3,
            ResultAt=old.AddSeconds(ids.Count),ReceivedAt=old.AddSeconds(ids.Count),GroupName="TEST_GROUP",
            OperatorId=ids.Count is 0 or 3 ? "OP-A" : "OP-B",
            PartNo=item.Item1=="A"?"PART-FRONT":"PART-REAR",
            PartName=item.Item1=="A"?"Front rotor":"Rear rotor",
            CycleTimeSeconds=10*(ids.Count+1),Shift="DAY",BalanceDetails=new BalanceResultDetail{RpmRef=1000} };
        db.ProductionResultEvents.Add(result);await db.SaveChangesAsync();ids.Add(result.Id);
        var latest=await db.SerialLatestResults.SingleOrDefaultAsync(x=>x.WorkOrderRefId==wo.Id && x.SerialNumber==item.Item1);
        if(latest==null)db.SerialLatestResults.Add(new(){WorkOrderRefId=wo.Id,ProcessType=balance,
            SerialNumber=item.Item1,ProductionResultEventId=result.Id});
        else latest.ProductionResultEventId=result.Id;
        await db.SaveChangesAsync();
    }
    var operatorProjection=new OperatorHourlySummaryService(db,Options.Create(new TimeOptions()));
    foreach(var result in await db.ProductionResultEvents.AsNoTracking().Where(x=>x.WorkOrderRefId==wo.Id)
        .OrderBy(x=>x.Id).ToListAsync())
        await operatorProjection.RecordAttemptAsync(result.ResultAt,result.OperatorId,result.MachineRefId,
            result.WorkOrderRefId,result.ProcessType,result.Result,result.CycleTimeSeconds,result.ReceivedAt,default);
    var latestPass=await db.SerialLatestResults.AsNoTracking().Where(x=>x.WorkOrderRefId==wo.Id &&
        x.ProductionResultEvent.Result=="PASS").Select(x=>x.ProductionResultEvent).SingleAsync();
    await operatorProjection.AdjustOutputAsync(latestPass.ResultAt,latestPass.OperatorId,latestPass.MachineRefId,
        latestPass.WorkOrderRefId,latestPass.ProcessType,1,latestPass.ReceivedAt,default);
    var performance=new OperatorPerformanceService(db,clock);
    var operatorPeriod=performance.ValidatePeriod(old.AddHours(-1),old.AddHours(1),balance);
    var leaderboardJson=JsonSerializer.SerializeToElement(await performance.GetLeaderboardAsync(operatorPeriod,10,default));
    var leaders=leaderboardJson.GetProperty("items").EnumerateArray().ToArray();
    Check(leaders.Length==2 && leaders[0].GetProperty("OperatorId").GetString()=="OP-B" &&
        leaders[0].GetProperty("Totals").GetProperty("Output").GetInt32()==1,
        "Operator leaderboard ranks latest PASS output without losing attempt attribution");
    var operatorDetail=await performance.GetOperatorAsync("OP-B",operatorPeriod,1,20,default);
    var operatorJson=JsonSerializer.SerializeToElement(operatorDetail);
    Check(operatorJson.GetProperty("workOrders").GetProperty("items").GetArrayLength()==1 &&
        operatorJson.GetProperty("workOrders").GetProperty("items")[0].GetProperty("WorkOrder").GetString()==wo.WorkOrderNumber,
        "Operator popup query aggregates first and resolves work-order metadata without client evaluation");
    var teamJson=JsonSerializer.SerializeToElement(await performance.GetWorkOrderOperatorsAsync(
        wo.WorkOrderNumber,operatorPeriod,default));
    Check(teamJson.GetProperty("operatorCount").GetInt32()==2 &&
        teamJson.GetProperty("output").GetInt32()==1,
        "Work-order operator detail preserves team size and contribution denominator");
    await operatorProjection.AdjustOutputAsync(latestPass.ResultAt,null,machine.Id,wo.Id,balance,1,old,default);
    var mixedTeam=JsonSerializer.SerializeToElement(await performance.GetWorkOrderOperatorsAsync(
        wo.WorkOrderNumber,operatorPeriod,default));
    var mixedDetail=JsonSerializer.SerializeToElement(await performance.GetOperatorAsync("OP-B",operatorPeriod,1,20,default));
    Check(mixedTeam.GetProperty("output").GetInt32()==2 && mixedTeam.GetProperty("unassignedOutput").GetInt32()==1 &&
        mixedTeam.GetProperty("items")[0].GetProperty("ContributionPercent").GetDecimal()==50 &&
        mixedDetail.GetProperty("workOrders").GetProperty("items")[0].GetProperty("ContributionPercent").GetDecimal()==50,
        "Operator card and team use the same WO denominator including unassigned output");
    await db.OperatorHourlySummaries.Where(x=>x.WorkOrderRefId==wo.Id &&
        x.OperatorId==OperatorHourlySummaryService.UnassignedOperator).ExecuteDeleteAsync();
    var hourlyJson=JsonSerializer.SerializeToElement(await performance.GetMachineHourlyAsync(
        machine.MachineId,operatorPeriod,default));
    Check(hourlyJson.GetProperty("items").GetArrayLength()==1 &&
        hourlyJson.GetProperty("items")[0].GetProperty("Operators").GetArrayLength()==2,
        "Machine hourly operator query is translated by PostgreSQL and returns identified operators");
    var concurrentAt=old.AddHours(3);
    await Task.WhenAll(Enumerable.Range(0,12).Select(async _ =>
    {
        await using var concurrentDb=Context();
        var projection=new OperatorHourlySummaryService(concurrentDb,Options.Create(new TimeOptions()));
        await projection.RecordAttemptAsync(concurrentAt,"OP-RACE",machine.Id,wo.Id,balance,"PASS",10,
            concurrentAt,default);
    }));
    Check(await db.OperatorHourlySummaries.Where(x=>x.WorkOrderRefId==wo.Id && x.OperatorId=="OP-RACE")
        .SumAsync(x=>x.PassAttempts)==12,
        "Concurrent operator attempts use one atomic upsert without lost updates");
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO mes_delivery(result_id,wo,process,result,state,received_at,updated_at,destination,attempts)
        VALUES ({ids[2]},{wo.WorkOrderNumber},{(short)1},{(short)1},mes_delivery_state_code('SENT'),{old},{old},
                {"{\"Group\":\"ROTOR_BALANCE_R\",\"Section\":\"TEST\"}"}::jsonb,1)
        """);
    db.ProductionHourlySummaries.Add(new(){WorkOrderRefId=wo.Id,MachineRefId=machine.Id,
        ProcessType=balance,BucketStart=old,PassAttempts=2,FailAttempts=1,TestFailAttempts=1,Output=1,
        CycleTimeTotalSeconds=100,CycleTimeSamples=4,RpmTotal=4000,RpmSamples=4,UpdatedAt=old});
    db.WorkOrderProductionScopes.Add(new(){WorkOrderRefId=wo.Id,MachineRefId=machine.Id,GroupName="TEST_GROUP",
        StationName="TEST",LineName="TEST",FirstResultAt=old,LastResultAt=old,ResultCount=4,UpdatedAt=old});
    await db.SaveChangesAsync();db.ChangeTracker.Clear();
    var assignment=new Dictionary<string,string?>{[mac]=wo.WorkOrderNumber};
    using var chartCache = new Microsoft.Extensions.Caching.Memory.MemoryCache(
        new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
    var chartService = new DashboardQueryService(db,chartCache,clock,Options.Create(new TimeOptions()));
    var chart = JsonSerializer.SerializeToElement(await chartService.GetProductionOutputAsync(
        new ProductionOutputParameters { MachineId=mac, ProcessType=balance, Bucket="day",
            From=old.AddHours(-1), To=old.AddHours(1) },default));
    Check(chart.GetProperty("items")[0].GetProperty("OperatorCount").GetInt32()==2,
        "Machine chart returns distinct operator counts alongside production totals");
    Check((await CurrentWorkOrderCycleTime.ReadAsync(db,assignment,balance,default))[mac]==25m,
        "Current WO cycle time uses weighted attempt samples from hourly summaries");
    var liveYieldMethod=typeof(RotorMonitor.Api.Endpoints.WorkOrderEndpoints).GetMethod("GetYieldAsync",
        System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
    var liveYield=await (Task<IResult>)liveYieldMethod.Invoke(null,new object[]{wo.WorkOrderNumber,db,CancellationToken.None})!;
    var liveJson=JsonSerializer.SerializeToElement(((IValueHttpResult)liveYield).Value);
    var liveProcess=liveJson.GetProperty("processes").EnumerateArray().Single(x=>x.GetProperty("ProcessType").GetString()==balance);
    Check(liveProcess.GetProperty("InputQty").GetInt32()==3 && liveProcess.GetProperty("PassQty").GetInt32()==1 &&
        liveProcess.GetProperty("FailQty").GetInt32()==1 && liveProcess.GetProperty("TestFailQty").GetInt32()==1,
        "Optimized live Yield preserves PASS/FAIL/NG counts and excludes an older repeated-SN attempt");
    var liveParts=liveProcess.GetProperty("Parts").EnumerateArray().ToDictionary(
        x=>x.GetProperty("PartNo").GetString()!);
    Check(liveParts["PART-FRONT"].GetProperty("TargetQty").GetInt32()==100 &&
        liveParts["PART-FRONT"].GetProperty("FailQty").GetInt32()==1 &&
        liveParts["PART-REAR"].GetProperty("TargetQty").GetInt32()==120 &&
        liveParts["PART-REAR"].GetProperty("MesSentQty").GetInt32()==1 &&
        liveParts["PART-REAR"].GetProperty("MesGroups").EnumerateArray().Single().GetString()=="ROTOR_BALANCE_R" &&
        liveParts["PART-REAR"].GetProperty("PassQty").GetInt32()==1 &&
        liveParts["PART-REAR"].GetProperty("TestFailQty").GetInt32()==1 &&
        liveParts["PART-REAR"].GetProperty("Machines").GetArrayLength()==1,
        "Live Yield returns target, result totals and machines separately for each Part No");
    Check(decimal.Round(liveProcess.GetProperty("NgYieldPercent").GetDecimal(),2)==99.55m,
        "Live process Material Yield uses the sum of available Part No targets instead of the WO target");
    Check(!(await Service(db).ArchiveDetailsBatchAsync(summary.Id,default)).Progress,
        "Missing MES deliveries block archive even for an expired production deadline");
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO mes_delivery(result_id,wo,process,result,state,received_at,updated_at,attempts)
        VALUES ({ids[0]},{wo.WorkOrderNumber},1,1,mes_delivery_state_code('SENT'),{old},{old},1),
               ({ids[1]},{wo.WorkOrderNumber},1,2,mes_delivery_state_code('QUEUED'),{old},{old},0),
               ({ids[3]},{wo.WorkOrderNumber},1,3,mes_delivery_state_code('EXCLUDED_NG'),{old},{old},0);
        UPDATE work_order_process_summaries SET mes_retention_delay=interval '90 days',"PurgeAfter"=NULL
            WHERE "Id"={summary.Id}
        """);
    Check(!(await Service(db).ArchiveDetailsBatchAsync(summary.Id,default)).Progress,
        "Pending Material Fail blocks retention");
    await using (var testMode = await db.Database.BeginTransactionAsync())
    {
        async Task<DateTimeOffset?> Start() => await db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT mes_retention_start({wo.Id},1::smallint,{old}) AS "Value"
            """).SingleAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery SET state=10,test_excluded=true WHERE result_id={ids[1]}
            """);
        Check(await Start()==old.AddTicks(-(old.Ticks % 10)), "Test exclusions permit retention from completion");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery SET state=6 WHERE result_id={ids[0]}
            """);
        Check(await Start()==null, "Real delivery failure still blocks mixed test orders");
        await testMode.RollbackAsync();
    }
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        UPDATE mes_delivery SET state=mes_delivery_state_code('SENT'),updated_at={now} WHERE result_id={ids[1]}
        """);
    Check(await db.WorkOrderProcessSummaries.AnyAsync(x=>x.Id==summary.Id && x.CompletedAt==old &&
        x.PurgeAfter==old.ToOffset(TimeSpan.FromHours(7)).AddMonths(2).ToUniversalTime()),
        "Late MES confirmation does not change the production completion date");
    db.ChangeTracker.Clear();
    await db.WorkOrderProcessSummaries.Where(x=>x.Id==summary.Id).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.PassAttemptQty,99));
    try { await Service(db).ArchiveDetailsBatchAsync(summary.Id,default);throw new Exception("Mismatched totals were accepted."); }
    catch(InvalidOperationException ex) when(ex.Message.Contains("Source totals disagree"))
    { Check(await db.ProductionResultEvents.CountAsync(x=>x.WorkOrderRefId==wo.Id)==4,
        "A source/summary mismatch blocks deletion and preserves every result"); }
    await db.WorkOrderProcessSummaries.Where(x=>x.Id==summary.Id).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.PassAttemptQty,2));
    // Inject failure after daily summaries are saved but before source deletion.
    await using(var failedDb=Context(new FailSourceDelete()))
    {
        try { await Service(failedDb).ArchiveDetailsBatchAsync(summary.Id,default);throw new Exception("Expected injected failure."); }
        catch(InjectedFailure) { }
    }
    Check(await db.ProductionResultEvents.CountAsync(x=>x.WorkOrderRefId==wo.Id)==4 &&
        !await db.ProductionDailySummaries.AnyAsync(x=>x.WorkOrderRefId==wo.Id) &&
        await db.OperatorHourlySummaries.AnyAsync(x=>x.WorkOrderRefId==wo.Id) &&
        await db.WorkOrderProcessSummaries.AnyAsync(x=>x.Id==summary.Id && x.Status=="COMPLETED"),
        "Failure rolls back summary preparation, state transition and source deletion together");
    var first=await Service(db).ArchiveDetailsBatchAsync(summary.Id,default);
    Check(first.Progress && !first.Finished && first.DeletedRows==2,"Compressed detail deletion obeys batch size and commits a resumable checkpoint");
    Check(await db.OperatorHourlySummaries.AnyAsync(x=>x.WorkOrderRefId==wo.Id),
        "Operator hourly projection survives compression");
    Check((await CurrentWorkOrderCycleTime.ReadAsync(db,assignment,balance,default))[mac]==25m,
        "Cycle time remains correct during partial source deletion without counting daily and raw twice");
    var daily=await db.ProductionDailySummaries.AsNoTracking().SingleAsync(x=>x.WorkOrderRefId==wo.Id);
    Check(daily.PassAttempts==2 && daily.FailAttempts==1 && daily.TestFailAttempts==1 && daily.Output==1 &&
        daily.CycleTimeSamples==4 && daily.RpmSamples==4,"Daily totals preserve attempts, latest PASS output, cycles and RPM");
    var distribution=typeof(RotorMonitor.Api.Endpoints.WorkOrderEndpoints).GetMethod("GetWeightDistributionAsync",
        System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
    foreach (var field in new[]{"gav","ang"})
    {
        var distributionResult=await (Task<IResult>)distribution.Invoke(null,new object[]{wo.WorkOrderNumber,balance,field,db,CancellationToken.None})!;
        var distributionJson=JsonSerializer.SerializeToElement(((IValueHttpResult)distributionResult).Value);
        Check(distributionJson.GetProperty("totalTest").GetInt32()==3 &&
            distributionJson.GetProperty("groupBy").GetString()==field, "Compressed distribution retains latest serial counts for "+field);
    }
    var hash=await db.Database.SqlQuery<byte[]>($"SELECT checksum AS \"Value\" FROM production_archive_chunks WHERE summary_id={summary.Id} AND chunk_no=2").SingleAsync();
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE production_archive_chunks SET checksum=decode(repeat('00',32),'hex') WHERE summary_id={summary.Id} AND chunk_no=2");
    try
    {
        await Service(db).ArchiveDetailsBatchAsync(summary.Id,default);
        throw new Exception("Corrupt archive was accepted.");
    }
    catch (InvalidDataException)
    {
        Check(await db.ProductionResultEvents.CountAsync(x=>x.WorkOrderRefId==wo.Id)==2,
            "Corrupt chunk stops resumed deletion and preserves remaining source");
    }
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE production_archive_chunks SET checksum={hash} WHERE summary_id={summary.Id} AND chunk_no=2");
    var exportMethod=typeof(RotorMonitor.Api.Endpoints.MachineEndpoints).GetMethod("ExportWorkOrderAsync",
        System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
    var export=(IResult)exportMethod.Invoke(null,new object[]{
        new RotorMonitor.Api.Endpoints.MachineEndpoints.WorkOrderExport(wo.WorkOrderNumber,balance,["PART-REAR"]),
        db,CancellationToken.None})!;
    var services=new Microsoft.Extensions.DependencyInjection.ServiceCollection();
    Microsoft.Extensions.DependencyInjection.LoggingServiceCollectionExtensions.AddLogging(services);
    await using var provider=Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
    var archiveHttp=new DefaultHttpContext { RequestServices=provider };
    await using var excel=new MemoryStream();
    archiveHttp.Response.Body=excel;
    await export.ExecuteAsync(archiveHttp);
    excel.Position=0;
    using(var file=DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(excel,false))
    {
        var sheet=file.WorkbookPart!.WorksheetParts.Single().Worksheet;
        Check(sheet.Descendants<DocumentFormat.OpenXml.Spreadsheet.Row>().Count()==3 &&
            sheet.InnerText.Contains("PART-REAR") && !sheet.InnerText.Contains("PART-FRONT"),
            "Excel exports selected archived parts exactly once during partial cleanup");
    }
    var pageMethod=typeof(RotorMonitor.Api.Endpoints.WorkOrderEndpoints).GetMethod("ReadArchiveAsync",
        System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
    async Task<JsonElement> ArchivePage(int page)
    {
        var response=await (Task<IResult>)pageMethod.Invoke(null,new object[]{wo.WorkOrderNumber,balance,mac,page,db,CancellationToken.None})!;
        return JsonSerializer.SerializeToElement(((IValueHttpResult)response).Value);
    }
    Check((await ArchivePage(1)).GetProperty("items").GetArrayLength()==2 &&
          (await ArchivePage(2)).GetProperty("items").GetArrayLength()==2,
        "All archived rows are readable during partial hot deletion");
    await using(var competing=Context())
    {
        var race=await Task.WhenAll(Service(db).ArchiveDetailsBatchAsync(summary.Id,default),
            Service(competing).ArchiveDetailsBatchAsync(summary.Id,default));
        Check(race.Sum(x=>x.DeletedRows)==2 && race.Count(x=>x.Progress)==1,
            "Concurrent workers resume one archive exactly once");
    }
    await Drain(()=>Service(db).ArchiveDetailsBatchAsync(summary.Id,default));
    Check(!await db.ProductionResultEvents.AnyAsync(x=>x.WorkOrderRefId==wo.Id) &&
        !await db.BalanceResultDetails.AnyAsync(x=>ids.Contains(x.ProductionResultEventId)) &&
        !await db.SerialLatestResults.AnyAsync(x=>x.WorkOrderRefId==wo.Id),"Detail deletion removes child measurements and serial pointers without FK errors");
    Check(await db.WorkOrderGroups.AnyAsync(x=>x.WorkOrderRefId==wo.Id) &&
        await db.WorkOrderProductionScopes.AnyAsync(x=>x.WorkOrderRefId==wo.Id) &&
        await db.ProductionHourlySummaries.AnyAsync(x=>x.WorkOrderRefId==wo.Id),"Archive keeps MES groups, scope and hourly summaries");
    Check(!(await Service(db).ArchiveDetailsBatchAsync(summary.Id,default)).Progress &&
        (await db.ProductionDailySummaries.AsNoTracking().SingleAsync(x=>x.WorkOrderRefId==wo.Id)).PassAttempts==2,
        "Repeating an archived batch does not count results twice");
    var yieldMethod=typeof(RotorMonitor.Api.Endpoints.WorkOrderEndpoints).GetMethod("GetYieldAsync",
        System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
    var yieldResult=await (Task<Microsoft.AspNetCore.Http.IResult>)yieldMethod.Invoke(null,new object[]{wo.WorkOrderNumber,db,CancellationToken.None})!;
    var yieldValue=(Microsoft.AspNetCore.Http.IValueHttpResult)yieldResult;
    var yieldJson=JsonSerializer.SerializeToElement(yieldValue.Value);
    var yieldProcess=yieldJson.GetProperty("processes").EnumerateArray().Single(x=>x.GetProperty("ProcessType").GetString()==balance);
    Check(yieldProcess.GetProperty("InputQty").GetInt32()==3 && yieldProcess.GetProperty("PassQty").GetInt32()==1 &&
        yieldProcess.GetProperty("FailQty").GetInt32()==1 && yieldProcess.GetProperty("TestFailQty").GetInt32()==1,
        "Yield still returns separate PASS, FAIL and Test fail totals after source retention");
    if (isolatedRetention && args.Contains("--archive-restore"))
    {
        await ArchiveRestoreCheck.RunAsync(connection,wo.WorkOrderNumber,balance,mac);
        Check(true,"PostgreSQL dump and restore retain the archive across twelve concurrent readers");
    }
    Check(yieldProcess.GetProperty("Compressed").GetBoolean() &&
        yieldProcess.GetProperty("Parts").GetArrayLength()==2, "Archive retains part breakdown");
    Check(yieldProcess.GetProperty("NgYieldPercent").GetDecimal()==liveProcess.GetProperty("NgYieldPercent").GetDecimal(),
        "Archived material yield matches live part targets");
    Check(!(await Service(db).PurgeProcessBatchAsync(wo.Id,balance,default)).Progress,"100-day history is kept until the one-year deadline");
    Check(!await db.ProductionDailySummaries.FromSqlRaw("SELECT * FROM production_daily_fallback")
        .AnyAsync(d=>d.WorkOrderRefId==wo.Id),"Dashboard never adds daily totals over retained hourly results");
    Check(await db.OperatorHourlySummaries.AnyAsync(x=>x.WorkOrderRefId==wo.Id),
        "Annual ranking retains the operator source until the expiry gate");
    var recent=await Order("_recent",now.AddMonths(-1));var recentSummary=await Summary(recent,balance);
    Check(!(await Service(db).ArchiveDetailsBatchAsync(recentSummary.Id,default)).Progress,"One-month-old WO details are not eligible");
    // Retesting the same serial updates its single latest result for the process.
    foreach (var item in new[] { (Result: "PASS", Attempt: 1), (Result: "NG", Attempt: 2) })
    {
        var e = new ProductionResultEvent { EventId = Guid.NewGuid(), MachineRefId = machine.Id,
            WorkOrderRefId = recent.Id, ProcessType = balance, SerialNumber = "REPEATED-SN",
            AttemptNo = item.Attempt, Result = item.Result, ResultAt = now.AddDays(-89).AddSeconds(item.Attempt),
            ReceivedAt = now.AddDays(-89), GroupName = "TEST_GROUP" };
        db.ProductionResultEvents.Add(e);
        await db.SaveChangesAsync();
        var latest = await db.SerialLatestResults.SingleOrDefaultAsync(x =>
            x.WorkOrderRefId == recent.Id && x.ProcessType == balance && x.SerialNumber == e.SerialNumber);
        if (latest == null)
            db.SerialLatestResults.Add(new() { WorkOrderRefId = recent.Id, ProcessType = balance,
                SerialNumber = e.SerialNumber, ProductionResultEventId = e.Id });
        else latest.ProductionResultEventId = e.Id;
        await db.SaveChangesAsync();
    }
    recentSummary.CurrentTestFailQty = 1;
    recentSummary.TestFailAttemptQty = 1;
    await db.SaveChangesAsync();
    var retestYield=await (Task<Microsoft.AspNetCore.Http.IResult>)yieldMethod.Invoke(null,new object[]{recent.WorkOrderNumber,db,CancellationToken.None})!;
    var retestJson=JsonSerializer.SerializeToElement(((Microsoft.AspNetCore.Http.IValueHttpResult)retestYield).Value);
    var retestProcess=retestJson.GetProperty("processes").EnumerateArray().Single(x=>x.GetProperty("ProcessType").GetString()==balance);
    Check(retestProcess.GetProperty("InputQty").GetInt32()==1 && retestProcess.GetProperty("PassQty").GetInt32()==0 &&
        retestProcess.GetProperty("FailQty").GetInt32()==0 && retestProcess.GetProperty("TestFailQty").GetInt32()==1,
        "Optimized live Yield counts the latest NG once for a repeated serial in the same process");

    // A shared WO with expired Balance and current Insert must retain its Insert and scopes.
    db.ChangeTracker.Clear();
    var expired=await Order("_YEAR",now.AddYears(-1).AddDays(-1));
    var expiredSummary=await Summary(expired,balance,"ARCHIVED");
    await db.WorkOrderProcessSummaries.Where(x=>x.Id==expiredSummary.Id).ExecuteUpdateAsync(s=>s
        .SetProperty(x=>x.DetailRetentionStartedAt,old).SetProperty(x=>x.DetailRetentionCompletedAt,old));
    var activeInsert=await Summary(expired,insert,"ACTIVE");
    db.WorkOrderProductionScopes.Add(new(){WorkOrderRefId=expired.Id,MachineRefId=machine.Id,
        FirstResultAt=expired.CompletedAt!.Value,LastResultAt=expired.CompletedAt.Value,UpdatedAt=old});
    db.MachineStates.Add(new(){MachineRefId=machine.Id,CurrentWorkOrderRefId=expired.Id,Status=MachineStatus.Standby,
        LastHeartbeatAt=old,UpdatedAt=old});
    db.MachineProcessStates.Add(new(){MachineRefId=machine.Id,ProcessType=balance,CurrentWorkOrderRefId=expired.Id});
    var open=new ProductionIssue{MachineRefId=machine.Id,MachineId=machine.MachineId,WorkOrderRefId=expired.Id,
        WorkOrder=expired.WorkOrderNumber,ProcessType=balance,Category="ARCHIVED_LATE_RESULT",Status="OPEN",
        FirstSeenAt=old,LastSeenAt=old,LastResultAt=old,LastEventId=Guid.NewGuid()};
    db.ProductionIssues.Add(open);await db.SaveChangesAsync();var issueId=open.Id;
    db.ProductionIssueActions.Add(new(){ProductionIssueId=issueId,At=old,Action="OPENED",Actor="TEST",WorkOrderRefId=expired.Id});
    await db.SaveChangesAsync();db.ChangeTracker.Clear();
    Check(!(await Service(db).PurgeProcessBatchAsync(expired.Id,balance,default)).Progress,"An open issue blocks one-year WO deletion");
    await db.ProductionIssues.Where(x=>x.Id==issueId).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.Status,"RESOLVED").SetProperty(x=>x.ResolvedAt,old));
    await db.MachineStates.Where(x=>x.MachineRefId==machine.Id).ExecuteUpdateAsync(s=>s
        .SetProperty(x=>x.Status,MachineStatus.Run).SetProperty(x=>x.LastHeartbeatAt,now));
    Check(!(await Service(db).PurgeProcessBatchAsync(expired.Id,balance,default)).Progress,"A live RUN heartbeat blocks history deletion");
    await db.MachineStates.Where(x=>x.MachineRefId==machine.Id).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.Status,MachineStatus.Standby));
    await Drain(()=>Service(db).PurgeProcessBatchAsync(expired.Id,balance,default));
    Check(await db.WorkOrders.AnyAsync(x=>x.Id==expired.Id && x.PurgedProcessMask==1) &&
        await db.WorkOrderProcessSummaries.AnyAsync(x=>x.Id==activeInsert.Id) &&
        await db.WorkOrderProductionScopes.AnyAsync(x=>x.WorkOrderRefId==expired.Id),"Purging Balance preserves shared WO, Insert summary and scopes");
    var request=new ProductionResultRequest(Guid.NewGuid(),now,
        new MachinePayload("TEST","TEST","TEST",mac),
        new ProductionPayload(expired.WorkOrderNumber,prefix+"SN",null,null),
        new ProductionResultPayload("PASS",10,null,null),balance);
    try { await Ingestion(db).AcceptAsync(request,default);throw new Exception("Expired process was re-created."); }
    catch(ProductionHistoryExpiredException){Check(true,"Ingestion cannot re-create purged Balance while Insert is retained");}
    Check(!await db.ProductionIssues.AnyAsync(x=>x.Id==issueId) && !await db.ProductionIssueActions.AnyAsync(x=>x.ProductionIssueId==issueId),
        "Closed issues and their actions are removed together");
    Check(await db.Machines.AnyAsync(x=>x.Id==machine.Id) && await db.MachineStates.AnyAsync(x=>x.MachineRefId==machine.Id && x.CurrentWorkOrderRefId==null) &&
        await db.MachineProcessStates.AnyAsync(x=>x.MachineRefId==machine.Id && x.CurrentWorkOrderRefId==null),"Machine masters and states survive with expired assignments cleared");
    Check(!(await Service(db).PurgeWorkOrderBatchAsync(expired.Id,default)).Progress,"Shared WO cannot be deleted while Insert remains");
    var otherActivity=new MachineActivityEvent{MachineRefId=machine.Id,WorkOrderRefId=recent.Id,PreviousWorkOrderRefId=expired.Id,
        EventType="WORK_ORDER_CHANGED",OccurredAt=now,CreatedAt=now};
    db.MachineActivityEvents.Add(otherActivity);await db.SaveChangesAsync();var otherActivityId=otherActivity.Id;
    await db.WorkOrderProcessSummaries.Where(x=>x.Id==activeInsert.Id).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.Status,"ARCHIVED")
        .SetProperty(x=>x.DetailRetentionStartedAt,old).SetProperty(x=>x.DetailRetentionCompletedAt,old));
    await Drain(()=>Service(db).PurgeProcessBatchAsync(expired.Id,insert,default));
    await db.WorkOrders.Where(x=>x.Id==expired.Id).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.Status,"ARCHIVED"));
    await Drain(()=>Service(db).PurgeWorkOrderBatchAsync(expired.Id,default));
    Check(!await db.WorkOrders.AnyAsync(x=>x.Id==expired.Id) &&
        await db.MachineActivityEvents.AnyAsync(x=>x.Id==otherActivityId && x.PreviousWorkOrderRefId==null),"Final WO purge keeps another WO's activity and clears only its expired reference");
    var missingYield=await (Task<Microsoft.AspNetCore.Http.IResult>)yieldMethod.Invoke(null,new object[]{expired.WorkOrderNumber,db,CancellationToken.None})!;
    Check(((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)missingYield).StatusCode==404,
        "Yield no longer exposes a fully expired WO after one year");
    try { await Ingestion(db).AcceptAsync(request with { EventId=Guid.NewGuid(),ResultAt=now.AddYears(-2) },default);
        throw new Exception("Expired WO was auto-provisioned."); }
    catch(ProductionHistoryExpiredException){Check(true,"An old queued result cannot auto-provision a deleted WO");}
    db.ChangeTracker.Clear();
    var insertOnly=await Order("_INSERT_ONLY",now.AddYears(-1).AddDays(-2));
    var insertOnlySummary=await Summary(insertOnly,insert);
    await db.WorkOrderProcessSummaries.Where(x=>x.Id==insertOnlySummary.Id).ExecuteUpdateAsync(s=>s
        .SetProperty(x=>x.CurrentPassQty,0).SetProperty(x=>x.CurrentFailQty,0).SetProperty(x=>x.CurrentTestFailQty,0)
        .SetProperty(x=>x.PassAttemptQty,0).SetProperty(x=>x.FailAttemptQty,0).SetProperty(x=>x.TestFailAttemptQty,0));
    await db.WorkOrders.Where(x=>x.Id==insertOnly.Id).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.CompletedAt,(DateTimeOffset?)null));
    await Drain(()=>Service(db).ArchiveDetailsBatchAsync(insertOnlySummary.Id,default));
    Check(await db.WorkOrders.AnyAsync(x=>x.Id==insertOnly.Id && x.CompletedAt==insertOnlySummary.CompletedAt),
        "Insert-only archive sets the shared WO completion date from its process");
    if (isolatedRetention && args.Contains("--archive-load"))
    {
        var largePolicy=Options.Create(new RetentionOptions { BatchSize=1000, ArchiveChunkSize=1000 });
        var archiver=new RetentionMaintenanceService(db,largePolicy,Options.Create(new TimeOptions()),clock,
            NullLogger<RetentionMaintenanceService>.Instance);
        foreach (var size in new[]{1000,10000,100000})
        {
            var order=await Order("_LOAD"+size,old);
            var scope=await Summary(order,balance);
            // Synthetic bulk seeding skips per-piece dispatch and group replay only in the disposable DB.
            await using var seed=await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE production_result_events DISABLE TRIGGER USER; ALTER TABLE mes_delivery DISABLE TRIGGER USER");
            db.Database.SetCommandTimeout(180);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE work_order_process_summaries SET "CurrentPassQty"={size},"CurrentFailQty"=0,
                    "CurrentTestFailQty"=0,"PassAttemptQty"={size},"FailAttemptQty"=0,"TestFailAttemptQty"=0
                    WHERE "Id"={scope.Id};
                WITH events AS (
                  INSERT INTO production_result_events("EventId","SchemaVersion","ProcessType","ResultAt","ReceivedAt",
                    "MachineRefId","WorkOrderRefId","SerialNumber","AttemptNo","Result","Disposition","Shift","PartNo","GroupName")
                  SELECT gen_random_uuid(),1,1,{old}+i*interval '1 second',{old}+i*interval '1 second',
                    {machine.Id},{order.Id},'LOAD-'||i,1,1,1,1,'P','G'
                  FROM generate_series(1,{size}) i RETURNING "Id","SerialNumber"
                ), pointers AS (
                  INSERT INTO serial_latest_results("ProcessType","WorkOrderRefId","SerialNumber","ProductionResultEventId")
                  SELECT 1,{order.Id},"SerialNumber","Id" FROM events
                )
                INSERT INTO mes_delivery(result_id,wo,process,result,state,received_at,updated_at,attempts)
                SELECT "Id",{order.WorkOrderNumber},1,1,8,{old},{old},1 FROM events
                """);
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE production_result_events ENABLE TRIGGER USER; ALTER TABLE mes_delivery ENABLE TRIGGER USER");
            await seed.CommitAsync();
            db.Database.SetCommandTimeout(30);
            await db.Database.ExecuteSqlRawAsync("ANALYZE production_result_events; ANALYZE serial_latest_results; ANALYZE mes_delivery");
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            var firstBatch=await archiver.ArchiveDetailsBatchAsync(scope.Id,default);
            Check(firstBatch.Progress,"Bulk capture "+size+" "+firstBatch.BlockedReason);
            var stats=await db.Database.SqlQuery<long>($"SELECT sum(octet_length(payload)) AS \"Value\" FROM production_archive_chunks WHERE summary_id={scope.Id}").SingleAsync();
            Console.WriteLine($"ARCHIVE LOAD n={size} firstBatchMs={elapsed.ElapsedMilliseconds} bytes={stats}");
            while(!firstBatch.Finished)
            {
                firstBatch=await archiver.ArchiveDetailsBatchAsync(scope.Id,default);
                if(!firstBatch.Progress) throw new Exception(firstBatch.BlockedReason);
            }
            Console.WriteLine($"ARCHIVE LOAD n={size} totalMs={elapsed.ElapsedMilliseconds}");
        }
    }
    if (isolatedRetention)
    {
        var cutoff=now.AddYears(-1).AddDays(-1);
        await db.WorkOrderProcessSummaries.Where(x=>x.Id==summary.Id)
            .ExecuteUpdateAsync(q=>q.SetProperty(x=>x.CompletedAt,cutoff));
        var waiting=await Service(db).PurgeProcessBatchAsync(wo.Id,balance,default);
        Check(!waiting.Progress && waiting.BlockedReason?.Contains("ranking snapshot")==true,
            "Missing operator month blocks final deletion");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ranking_rounds(month_start,process,revision,actor,reason)
              SELECT DISTINCT date_trunc('month',"BucketStart" AT TIME ZONE 'Asia/Bangkok')::date,1,1,'test','expiry'
              FROM operator_hourly_summaries WHERE "WorkOrderRefId"={wo.Id}
            """);
        await Drain(()=>Service(db).PurgeProcessBatchAsync(wo.Id,balance,default));
        Check(!await db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT FROM production_archive_chunks WHERE summary_id={summary.Id}) AS \"Value\"").SingleAsync()
            && !await db.OperatorHourlySummaries.AnyAsync(x=>x.WorkOrderRefId==wo.Id)
            && !await db.ProductionDailySummaries.AnyAsync(x=>x.WorkOrderRefId==wo.Id)
            && !await db.ProductionHourlySummaries.AnyAsync(x=>x.WorkOrderRefId==wo.Id),
            "Final process purge removes compressed chunks and all summaries together with their owner");
    }
    var operationalEvents=new List<Guid>();
    foreach(var disposition in new[]{"WO_OR_LINE_REJECTED","ARCHIVED_LATE"})
    {
        var eventId=Guid.NewGuid();operationalEvents.Add(eventId);
        db.ProductionResultEvents.Add(new(){EventId=eventId,MachineRefId=machine.Id,WorkOrderRefId=recent.Id,
            ProcessType=balance,SerialNumber="OPS-"+eventId,AttemptNo=1,Result="FAIL",
            Disposition=disposition,ReceivedAt=now.AddDays(-31),ResultAt=now.AddDays(-31)});
    }
    await db.SaveChangesAsync();
    var worker=await Service(db).RunOnceAsync(default);
    Check(!await db.ProductionResultEvents.AnyAsync(x=>operationalEvents.Contains(x.EventId)) &&
        await db.ProductionResultEvents.AnyAsync(x=>x.WorkOrderRefId==recent.Id && x.Disposition=="PRODUCTION"),
        "Operational cleanup deletes both rejected/archived-late categories while preserving old production rows");
    Check(worker.LockAcquired && worker.Blocked.Length==0 && !await db.WorkOrders.AnyAsync(x=>x.Id==insertOnly.Id),
        "The real worker selects, purges and finishes an expired Insert-only WO end to end");

    // These cleanups run in a rollback transaction so real expired leases are untouched.
    await using(var cleanupTx=await db.Database.BeginTransactionAsync())
    {
        var expiredLease=new MesSessionLease{SessionKeyHash=prefix+"expired",ProtectedSession="TEST",ExpiresAt=now.AddSeconds(-1),CreatedAt=old,LastUsedAt=old};
        var activeLease=new MesSessionLease{SessionKeyHash=prefix+"active",ProtectedSession="TEST",ExpiresAt=now.AddDays(1),CreatedAt=now,LastUsedAt=now};
        db.MesSessionLeases.AddRange(expiredLease,activeLease);
        db.MachineStatusEvents.AddRange(new MachineStatusEvent{MachineRefId=machine.Id,OccurredAt=now.AddYears(-2),ReceivedAt=old},
            new MachineStatusEvent{MachineRefId=machine.Id,OccurredAt=now.AddDays(-1),ReceivedAt=old});
        foreach(var age in new[]{-800,-500,-1}) db.MachineProcessChanges.Add(new(){MachineRefId=machine.Id,
            PreviousProcessType=balance,ProcessType=insert,ChangedAt=now.AddDays(age)});
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO machine_status_spans ("MachineRefId","ProcessType","Status","StartAt","EndAt")
            VALUES ({machine.Id},1,1,{now.AddYears(-2)},{now.AddYears(-1).AddDays(-1)}),
                   ({machine.Id},1,1,{now.AddYears(-2)},{now.AddDays(-1)})
            """);
        for(var i=0;i<100;i++)if(await Service(db).CleanupSessionsBatchAsync(default)<2)break;
        Check(!await db.MesSessionLeases.AnyAsync(x=>x.Id==expiredLease.Id) && await db.MesSessionLeases.AnyAsync(x=>x.Id==activeLease.Id),
            "Expired MES lease is deleted immediately; active lease survives");
        for(var i=0;i<100;i++){var r=await Service(db).CleanupHistoryBatchAsync(default);if(r.Events<2 && r.Spans<2 && r.Changes<2)break;}
        Check(await db.MachineStatusEvents.CountAsync(x=>x.MachineRefId==machine.Id)==1 &&
            await db.MachineProcessChanges.CountAsync(x=>x.MachineRefId==machine.Id)==2,
            "Status retention keeps recent events and one pre-cutoff process transition");
        Check(await db.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM machine_status_spans WHERE \"MachineRefId\"={machine.Id}").SingleAsync()==1,
            "A status span crossing the one-year boundary is preserved");
        await cleanupTx.RollbackAsync();db.ChangeTracker.Clear();
    }
    await db.Database.OpenConnectionAsync();
    try
    {
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_lock(741906,1)");
        await using var second=Context();
        Check(!(await Service(second).RunOnceAsync(default)).LockAcquired,"A second retention worker cannot run concurrently");
    }
    finally{await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(741906,1)");await db.Database.CloseConnectionAsync();}
    var protection=new EphemeralDataProtectionProvider();
    var rawCookie=Guid.NewGuid().ToString("N");
    var session=new MesSession{Id=prefix,EmployeeId="TEST",IsActive=true,Token="TEST",ExpiresAt=now.AddHours(1)};
    var raceLease=new MesSessionLease{SessionKeyHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawCookie))),
        ProtectedSession=protection.CreateProtector("RotorMonitor.MesSession.v1").Protect(JsonSerializer.Serialize(session)),
        ExpiresAt=now.AddHours(1),CreatedAt=now,LastUsedAt=old};
    db.MesSessionLeases.Add(raceLease);await db.SaveChangesAsync();leaseIds.Add(raceLease.Id);
    var http=new DefaultHttpContext();http.Request.Headers.Cookie=MesSessionStore.CookieName+"="+rawCookie;
    var normalStore=new MesSessionStore(db,null!,protection,clock);
    Check(await normalStore.GetForRequestAsync(http,true,default)!=null,"A valid MES session is still readable and its last-used timestamp updates");
    await using(var raceDb=Context(new DeleteLeaseBeforeTouch(raceLease.Id)))
    {
        var store=new MesSessionStore(raceDb,null!,protection,clock);
        Check(await store.GetForRequestAsync(http,false,default)==null,"Deleting a lease between reading and touching it returns an expired session instead of a concurrency error");
        await store.LogoutAsync(http,default);
    }
}
finally
{
    if (!isolatedRetention)
    {
    db.ChangeTracker.Clear();
    // Fixture ownership is by generated numeric IDs, never a broad table cleanup.
    foreach(var id in orderIds)
    {
        await db.MachineStates.Where(x=>x.CurrentWorkOrderRefId==id).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.CurrentWorkOrderRefId,(long?)null));
        await db.MachineProcessStates.Where(x=>x.CurrentWorkOrderRefId==id).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.CurrentWorkOrderRefId,(long?)null));
        await db.ProductionIssues.Where(x=>x.WorkOrderRefId==id).ExecuteDeleteAsync();
        await db.MachineActivityEvents.Where(x=>x.WorkOrderRefId==id).ExecuteDeleteAsync();
        await db.SerialLatestResults.Where(x=>x.WorkOrderRefId==id).ExecuteDeleteAsync();
        await db.ProductionResultEvents.Where(x=>x.WorkOrderRefId==id).ExecuteDeleteAsync();
        foreach(var table in new[]{"work_order_group_serials","work_order_group_machines","work_order_groups"})
#pragma warning disable EF1002 // Table names are a fixed allowlist; the WO ID is a SQL parameter.
            await db.Database.ExecuteSqlRawAsync($"DELETE FROM {table} WHERE \"WorkOrderRefId\"=@id",new NpgsqlParameter("id",id));
#pragma warning restore EF1002
        await db.ProductionDailySummaries.Where(x=>x.WorkOrderRefId==id).ExecuteDeleteAsync();
        await db.ProductionHourlySummaries.Where(x=>x.WorkOrderRefId==id).ExecuteDeleteAsync();
        await db.WorkOrderProductionScopes.Where(x=>x.WorkOrderRefId==id).ExecuteDeleteAsync();
        await db.WorkOrderProcessSummaries.Where(x=>x.WorkOrderRefId==id).ExecuteDeleteAsync();
        await db.WorkOrders.Where(x=>x.Id==id).ExecuteDeleteAsync();
    }
    foreach(var id in machineIds)
    {
        await db.MachineProcessStates.Where(x=>x.MachineRefId==id).ExecuteDeleteAsync();
        await db.MachineStates.Where(x=>x.MachineRefId==id).ExecuteDeleteAsync();
        await db.Machines.Where(x=>x.Id==id).ExecuteDeleteAsync();
    }
    await db.MesSessionLeases.Where(x=>leaseIds.Contains(x.Id)).ExecuteDeleteAsync();
    }
}
if (!isolatedRetention)
{
    var after=await Fingerprints();
    Check(before.All(x=>after.GetValueOrDefault(x.Key)==x.Value),"Every original table has the same row fingerprint after fixture cleanup");
}
Console.WriteLine(JsonSerializer.Serialize(new{passed=checks.Count,checks},new JsonSerializerOptions{WriteIndented=true}));

sealed class IsolatedRetentionDatabase(string connection) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        await using var db = new RotorMonitorDbContext(new DbContextOptionsBuilder<RotorMonitorDbContext>()
            .UseNpgsql(connection).Options);
        await db.Database.EnsureDeletedAsync();
    }
}

sealed class InjectedFailure:Exception { }
sealed class FailSourceDelete:DbCommandInterceptor
{
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData eventData,
        InterceptionResult<int> result,CancellationToken cancellationToken=default)
    {
        if(command.CommandText.StartsWith("DELETE FROM production_result_events",StringComparison.OrdinalIgnoreCase))throw new InjectedFailure();
        return ValueTask.FromResult(result);
    }
}
sealed class DeleteLeaseBeforeTouch(long id):DbCommandInterceptor
{
    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData eventData,
        InterceptionResult<int> result,CancellationToken cancellationToken=default)
    {
        if(command.CommandText.StartsWith("UPDATE mes_session_leases",StringComparison.OrdinalIgnoreCase))
        {
            await using var remove=command.Connection!.CreateCommand();
            remove.Transaction=command.Transaction;
            remove.CommandText="DELETE FROM mes_session_leases WHERE \"Id\"=@id";
            var parameter=remove.CreateParameter();parameter.ParameterName="id";parameter.Value=id;remove.Parameters.Add(parameter);
            await remove.ExecuteNonQueryAsync(cancellationToken);
        }
        return result;
    }
}

sealed class ScheduleTestHandler : HttpMessageHandler, IHttpClientFactory
{
    public string? Flag = "\u672A\u751F\u7522--Unproduced";
    public string? Route = "ROUTE1";
    public int Details;
    public HttpClient CreateClient(string name) => new(this,false) { BaseAddress = new Uri("https://test.invalid/") };
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/workorder/WO1/detail") Details++;
        var json = path switch
        {
            "/schedules" => JsonSerializer.Serialize(new {data = new[] {new {id=1,moNumber="WO1",model="MODEL",lineCode="STF1",
                flag=Flag,routeCode=Route,dpS_StartDate="2026-12-19T00:00:00Z",updateDate="2026-12-18T00:00:00Z"}}}),
            "/workorder/WO1/detail" => """{"targetQty":10,"items":[{"itemName":"ROTOR A","partNo":"PART1","planQty":10}]}""",
            _ => throw new Exception(path)
        };
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(json)});
    }
}
