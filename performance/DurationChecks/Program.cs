using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.MES.Services;
using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Production.Services;
using System.Text.Json;
using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Npgsql;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

using RotorMonitor.Api.Options;

// All test writes are session-local TEMP tables, never application tables.
var config = new ConfigurationBuilder().SetBasePath(Path.GetFullPath("Rotor_Monitor_Api"))
    .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", optional:true)
    .AddEnvironmentVariables().Build();
var builder = new NpgsqlConnectionStringBuilder(config.GetConnectionString("RotorMonitor")) { SearchPath="pg_temp", Pooling=false };
await using var connection = new NpgsqlConnection(builder.ConnectionString);
await connection.OpenAsync();
await using(var setup=new NpgsqlCommand("""
    CREATE TEMP TABLE machines (LIKE public.machines INCLUDING ALL);
    CREATE TEMP TABLE machine_states (LIKE public.machine_states INCLUDING ALL);
    CREATE TEMP TABLE machine_process_states (LIKE public.machine_process_states INCLUDING ALL);
    CREATE TEMP TABLE balance_result_details (LIKE public.balance_result_details INCLUDING ALL);
    CREATE TEMP TABLE serial_latest_results (LIKE public.serial_latest_results INCLUDING ALL);
    CREATE TEMP TABLE machine_status_spans (LIKE public.machine_status_spans INCLUDING ALL);
    CREATE TEMP TABLE machine_process_changes (LIKE public.machine_process_changes INCLUDING ALL);
    CREATE TEMP TABLE machine_production_runs (LIKE public.machine_production_runs INCLUDING ALL);
    CREATE TEMP TABLE machine_production_run_operators (LIKE public.machine_production_run_operators INCLUDING ALL);
    CREATE TEMP TABLE work_orders (LIKE public.work_orders INCLUDING ALL);
    CREATE TEMP TABLE work_order_process_summaries (LIKE public.work_order_process_summaries INCLUDING ALL);
    CREATE TEMP TABLE production_daily_summaries (LIKE public.production_daily_summaries INCLUDING ALL);
    CREATE TEMP TABLE production_hourly_summaries (LIKE public.production_hourly_summaries INCLUDING ALL);
    CREATE TEMP TABLE production_issues (LIKE public.production_issues INCLUDING ALL);
    CREATE TEMP TABLE production_issue_actions (LIKE public.production_issue_actions INCLUDING ALL);
    CREATE TEMP TABLE production_result_events (LIKE public.production_result_events INCLUDING ALL);
    ALTER TABLE pg_temp.production_issues ADD COLUMN IF NOT EXISTS "ProcessType" text;
    CREATE INDEX IF NOT EXISTS ix_status_spans_tracking_start ON machine_status_spans ("MachineId","ProcessType","StartAt");
    """,connection)) await setup.ExecuteNonQueryAsync();
await using var db=new RotorMonitorDbContext(new DbContextOptionsBuilder<RotorMonitorDbContext>().UseNpgsql(connection).Options);
var now=new DateTimeOffset(2026,11,12,5,0,0,TimeSpan.Zero);
for(var i=0;i<7;i++)db.Machines.Add(new Machine{MachineId=$"M{i}",MachineName=$"Machine {i}",ProcessType=ProductionProcesses.ActiveBalance,CreatedAt=now,UpdatedAt=now,FirstSeenAt=now,LastSeenAt=now});
foreach(var number in new[]{"A","B","REJECTED","CORRECTED","METRIC"})
    db.WorkOrders.Add(new WorkOrder{WorkOrderNumber=number,Model="TEST",TargetQty=100,CreatedAt=now,UpdatedAt=now});
await db.SaveChangesAsync();
var machineRefs=await db.Machines.ToDictionaryAsync(x=>x.MachineId,x=>x.Id);
var orderRefs=await db.WorkOrders.ToDictionaryAsync(x=>x.WorkOrderNumber,x=>x.Id);
async Task<JsonElement> Read(int page=1,string view="name",int days=1)=>JsonSerializer.SerializeToElement(await MachineStatusDurations.PageAsync(db,ProductionProcesses.ActiveBalance,days,page,view,now,default));
void Check(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("PASS: "+message);}
var empty=await Read();
Check(empty.GetProperty("items").GetArrayLength()==5&&empty.GetProperty("total").GetInt64()==7,"pagination returns 5 of 7");
var first=empty.GetProperty("items")[0];
Check(first.GetProperty("values").GetProperty("OFFLINE").GetDouble()==0&&first.GetProperty("availability").ValueKind==JsonValueKind.Null,"no history is unknown, never all-day Offline");
Check((await Read(2)).GetProperty("items").GetArrayLength()==2,"second page returns remaining 2");
// 30-second heartbeats merge; a timeout creates an Offline gap.
await MachineStatusDurations.TrackAsync(db,"M0",ProductionProcesses.ActiveBalance,"RUN",now.AddMinutes(-10),default);
await MachineStatusDurations.TrackAsync(db,"M0",ProductionProcesses.ActiveBalance,"RUN",now.AddMinutes(-9.5),default);
await MachineStatusDurations.TrackAsync(db,"M0",ProductionProcesses.ActiveBalance,"ERROR",now.AddMinutes(-9),default);
first=(await Read()).GetProperty("items")[0];
var values=first.GetProperty("values");
Check(Math.Abs(values.GetProperty("RUN").GetDouble()-60)<.01,"repeated Online heartbeat merges; status change ends old span");
Check(Math.Abs(values.GetProperty("ERROR").GetDouble()-120)<.01,"Alarm counts only until heartbeat timeout");
Check(Math.Abs(values.GetProperty("OFFLINE").GetDouble()-420)<.01,"missing heartbeat adds exactly 7 minutes Offline");
Check(Math.Abs(values.EnumerateObject().Sum(p=>p.Value.GetDouble())-43200)<.01,"durations sum to selected Bangkok day");
Check((await Read(1,"availability")).GetProperty("items")[0].GetProperty("id").GetString()=="M0","unknown availability sorts after tracked machines");
Check((await Read(1,"attention")).GetProperty("items")[0].GetProperty("id").GetString()=="M0","attention ranks tracked Alarm and Offline duration first");
foreach(var days in new[]{7,30}) {
    var longer=(await Read(1,"name",days)).GetProperty("items")[0];
    Check(Math.Abs(longer.GetProperty("values").GetProperty("OFFLINE").GetDouble()-420)<.01,$"{days}-day range preserves Offline duration; earlier time remains unknown");
}
await MachineStatusDurations.TrackAsync(db,"M0",ProductionProcesses.ActiveBalance,"RUN",now.AddMinutes(-1),default);
first=(await Read()).GetProperty("items")[0];
Check(Math.Abs(first.GetProperty("values").GetProperty("RUN").GetDouble()-120)<.01,"reconnection creates a new Online interval without filling the offline gap");
Check((await Read(99)).GetProperty("total").GetInt64()==7,"out-of-range page still returns total for client page correction");
db.MachineProcessChanges.AddRange(
    new MachineProcessChange{MachineRefId=machineRefs["M0"],PreviousProcessType=ProductionProcesses.ActiveBalance,ProcessType=ProductionProcesses.AutoInsertMagnetRubber,ChangedAt=now.AddMinutes(-5)},
    new MachineProcessChange{MachineRefId=machineRefs["M0"],PreviousProcessType=ProductionProcesses.AutoInsertMagnetRubber,ProcessType=ProductionProcesses.ActiveBalance,ChangedAt=now.AddMinutes(-2)});
await db.SaveChangesAsync();
first=(await Read()).GetProperty("items")[0];values=first.GetProperty("values");
Check(Math.Abs(values.GetProperty("NOT_ASSIGNED").GetDouble()-180)<.01,"3 minutes assigned elsewhere are reported separately");
Check(Math.Abs(values.GetProperty("OFFLINE").GetDouble()-180)<.01,"other-process assignment is excluded from Offline");
Check(Math.Abs(first.GetProperty("knownSeconds").GetDouble()-420)<.01,"availability denominator excludes other-process assignment");
Check(Math.Abs(values.EnumerateObject().Sum(p=>p.Value.GetDouble())-43200)<.01,"all durations including other-process assignment sum to full period");
await MachineStatusDurations.TrackAsync(db,"M2",ProductionProcesses.ActiveBalance,"RUN",now.AddDays(-2),default);
db.MachineProcessChanges.AddRange(
    new MachineProcessChange{MachineRefId=machineRefs["M2"],PreviousProcessType=ProductionProcesses.ActiveBalance,ProcessType=ProductionProcesses.AutoInsertMagnetRubber,ChangedAt=now.AddDays(-1)},
    new MachineProcessChange{MachineRefId=machineRefs["M2"],PreviousProcessType=ProductionProcesses.AutoInsertMagnetRubber,ProcessType=ProductionProcesses.ActiveBalance,ChangedAt=now.AddMinutes(-5)});
await db.SaveChangesAsync();
var crossing=(await Read()).GetProperty("items").EnumerateArray().Single(item=>item.GetProperty("id").GetString()=="M2");
Check(Math.Abs(crossing.GetProperty("values").GetProperty("NOT_ASSIGNED").GetDouble()-42900)<.01,"bounded process history retains assignment crossing the start of the selected day");
Check(Math.Abs(crossing.GetProperty("values").GetProperty("OFFLINE").GetDouble()-300)<.01,"only five minutes Offline after returning from the previous day's process");

var history=new MachineProductionHistoryService(db);
async Task Track(string wo,int minutes,string worker="OP") {
    await history.TrackAsync("M1",wo,worker,"PASS",now.AddMinutes(minutes),default);
    await db.SaveChangesAsync();
}
await Track("A",-30);await Track("B",-20);await Track("B",-10);
await Track("A",-40); // Older than even the first known run: closed historical point.
await Track("A",-25); // Belongs to the already closed A run.
await Track("B",-15,"OLD-OP");
var live=await db.MachineProductionRuns.Include(r=>r.WorkOrderRecord).SingleAsync(r=>r.MachineRefId==machineRefs["M1"]&&r.EndedAt==null);
Check(live.WorkOrderRecord!.WorkOrderNumber=="B"&&live.LastResultAt==now.AddMinutes(-10),"late WO results never rewind or close the live run");
Check(!await db.MachineProductionRuns.AnyAsync(r=>r.EndedAt<r.StartedAt),"no run ends before its start");
Check(await db.MachineProductionRuns.Where(r=>r.MachineRefId==machineRefs["M1"]).SumAsync(r=>r.PassAttempts)==6,"late results retain all production-history counts");
var worker=await db.MachineProductionRunOperators.SingleAsync(w=>w.MachineProductionRunId==live.Id&&w.OperatorId=="OP");
await Track("B",-18);
Check(worker.FirstSeenAt==now.AddMinutes(-20)&&worker.LastSeenAt==now.AddMinutes(-10),"operator first/last timestamps stay monotonic on out-of-order arrival");
var entered=new[]{new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)};
var active=new int[2];var order=new[]{new List<int>(),new List<int>()};
using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10))) {
    await MachineBatchScheduler.RunAsync(Enumerable.Range(0,8).ToArray(),i=>(i%2).ToString(),2,async(index,token)=>{
        var machine=index%2;
        if(Interlocked.Increment(ref active[machine])!=1)throw new Exception("Same machine processed concurrently.");
        if(index<2){entered[machine].SetResult();await Task.WhenAll(entered.Select(x=>x.Task)).WaitAsync(token);}
        await Task.Yield();order[machine].Add(index);Interlocked.Decrement(ref active[machine]);
    },deadline.Token);
}
Check(order[0].SequenceEqual(new[]{0,2,4,6})&&order[1].SequenceEqual(new[]{1,3,5,7}),"batch preserves per-machine order while different machines overlap");
using(var cancelled=new CancellationTokenSource()) {
    cancelled.Cancel();var called=false;
    try{await MachineBatchScheduler.RunAsync(new[]{1,2},i=>"one",2,(_,_)=>{called=true;return Task.CompletedTask;},cancelled.Token);throw new Exception("Expected cancellation.");}
    catch(OperationCanceledException){}
    Check(!called,"cancelled batch does not start queued results");
}
var guard=new SnapshotGuard();
await using(var overviewDb=new RotorMonitorDbContext(new DbContextOptionsBuilder<RotorMonitorDbContext>()
    .UseNpgsql(connection).AddInterceptors(guard).Options))
using(var cache=new MemoryCache(new MemoryCacheOptions())) {
    var overview=new DashboardQueryService(overviewDb,cache,TimeProvider.System,Options.Create(new TimeOptions()));
    await overview.GetOverviewAsync(default,1);
    Check(guard.Reads>5,"every actual Overview reader runs inside RepeatableRead snapshot");
    Check(overviewDb.Database.CurrentTransaction==null,"Overview releases snapshot transaction after completion");
    var reads=guard.Reads;await overview.GetOverviewAsync(default,1);
    Check(guard.Reads==reads,"cached Overview performs no database reads");
    Check(!guard.Commands.Any(sql=>sql.Contains("RpmTotal")||sql.Contains("RpmSamples")),"Overview no longer queries obsolete machine RPM metrics");
}
var counter=new CountReads();
await using(var cachedDb=new RotorMonitorDbContext(new DbContextOptionsBuilder<RotorMonitorDbContext>()
    .UseNpgsql(connection).AddInterceptors(counter).Options))
using(var cache=new MemoryCache(new MemoryCacheOptions())) {
    var cached=await MachineStatusDurations.CachedPageAsync(cachedDb,cache,ProductionProcesses.ActiveBalance,1,1,"name",TimeProvider.System,default);
    var count=counter.Reads;
    var same=await MachineStatusDurations.CachedPageAsync(cachedDb,cache,ProductionProcesses.ActiveBalance,1,1,"name",TimeProvider.System,default);
    Check(ReferenceEquals(cached,same)&&counter.Reads==count,"shared duration page cache suppresses repeat database queries");
    await MachineStatusDurations.CachedPageAsync(cachedDb,cache,ProductionProcesses.ActiveBalance,1,2,"name",TimeProvider.System,default);
    Check(counter.Reads>count,"different duration pages do not reuse the wrong cached page");
    var before=counter.Reads;
    var concurrent=await Task.WhenAll(Enumerable.Range(0,20).Select(_=>MachineStatusDurations.CachedPageAsync(
        cachedDb,cache,ProductionProcesses.ActiveBalance,1,1,"availability",TimeProvider.System,default)));
    Check(concurrent.All(item=>ReferenceEquals(item,concurrent[0]))&&counter.Reads-before==1,"20 concurrent viewers share one duration SQL calculation");
    var commandStart=counter.Commands.Count;
    var historyPage=await new ResultQueryService(cachedDb).GetByWorkOrderAsync("A",new RotorMonitor.Api.Contracts.ResultQueryParameters{IncludeTotal=false,PageSize=50},default);
    Check(!counter.Commands.Skip(commandStart).Any(sql=>sql.Contains("count(",StringComparison.OrdinalIgnoreCase)),"cursor result paging does not issue COUNT when total is disabled");
}
var gates=Enumerable.Range(0,10000).Select(i=>BoundedKeyedLock.For($"wo:{i}")).ToHashSet();
Check(gates.Count<=256,"keyed lock memory stays bounded across 10,000 WOs");
Check(!ReferenceEquals(BoundedKeyedLock.For("same"),BoundedKeyedLock.ForCache("same")),"slow provisioning cannot hold a duration cache lock stripe");
var gate=BoundedKeyedLock.For("provision:shared");await gate.WaitAsync();
var waiting=Enumerable.Range(0,30).Select(async _=>{var same=BoundedKeyedLock.For("provision:shared");await same.WaitAsync();try{return ReferenceEquals(gate,same);}finally{same.Release();}}).ToArray();
gate.Release();Check((await Task.WhenAll(waiting)).All(same=>same),"30 waiting requests share the original provision lock");
Check(ReferenceEquals(gate,BoundedKeyedLock.For("provision:shared")),"provision lock identity survives release and all waiters");
var issues=new ProductionIssueService(db);
ProductionResultEvent Rejection(string process)=>new(){EventId=Guid.NewGuid(),MachineRefId=machineRefs["M3"],Machine=db.Machines.Local.Single(x=>x.MachineId=="M3"),WorkOrderRefId=orderRefs["REJECTED"],WorkOrderRecord=db.WorkOrders.Local.Single(x=>x.WorkOrderNumber=="REJECTED"),ProcessType=process,SerialNumber="SERIAL",Result="FAIL",ResultAt=now.AddMinutes(-10),ReceivedAt=now.AddMinutes(-10)};
await issues.RecordIssueAsync(Rejection(ProductionProcesses.ActiveBalance),"WO_CLOSED_OR_FULL",default);
await issues.RecordIssueAsync(Rejection(ProductionProcesses.AutoInsertMagnetRubber),"WO_CLOSED_OR_FULL",default);
Check(await db.ProductionIssues.CountAsync(x=>x.MachineId=="M3")==2,"identical machine/WO exceptions are separate for Balance and Insert");
var correction=Rejection(ProductionProcesses.AutoInsertMagnetRubber);correction.WorkOrderRefId=orderRefs["CORRECTED"];correction.WorkOrderRecord=db.WorkOrders.Local.Single(x=>x.WorkOrderNumber=="CORRECTED");correction.Result="PASS";correction.ResultAt=now;correction.ReceivedAt=now;
await issues.ConsiderCorrectionAsync(correction,default);
Check(await db.ProductionIssues.AnyAsync(x=>x.ProcessType==ProductionProcesses.ActiveBalance&&x.Status=="OPEN")&&
    await db.ProductionIssues.AnyAsync(x=>x.ProcessType==ProductionProcesses.AutoInsertMagnetRubber&&x.Status=="VERIFYING"),"Insert correction never resolves or verifies a Balance exception");
var ackIssue=await db.ProductionIssues.AsNoTracking().SingleAsync(x=>x.ProcessType==ProductionProcesses.ActiveBalance);
var mutationGuard=new MutationGuard();
await using(var mutationDb=new RotorMonitorDbContext(new DbContextOptionsBuilder<RotorMonitorDbContext>().UseNpgsql(connection).AddInterceptors(mutationGuard).Options)) {
    var method=typeof(RotorMonitor.Api.Endpoints.ProductionIssueEndpoints).GetMethod("AcknowledgeAsync",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
    var actor=new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(new[]{new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name,"test")},"test"));
    var result=await (Task<Microsoft.AspNetCore.Http.IResult>)method.Invoke(null,new object[]{ackIssue.Id,new RotorMonitor.Api.Endpoints.ProductionIssueEndpoints.AcknowledgeRequest(ackIssue.LastSeenAt),actor,mutationDb,TimeProvider.System,CancellationToken.None})!;
    Check(((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)result).StatusCode==200&&mutationGuard.Locked,"acknowledgement acquires the ingestion machine lock before updating an issue");
}
Console.WriteLine("All status-duration PostgreSQL checks passed; temporary tables disappear on disconnect.");
var metricFrom=new DateTimeOffset(now.ToOffset(TimeSpan.FromHours(7)).Date.AddDays(-1),TimeSpan.FromHours(7)).ToUniversalTime();
var hour=new ProductionHourlySummary{MachineRefId=machineRefs["M5"],WorkOrderRefId=orderRefs["METRIC"],ProcessType=ProductionProcesses.ActiveBalance,BucketStart=now.AddHours(-1),PassAttempts=2,FailAttempts=1,Output=1,CycleTimeTotalSeconds=30,CycleTimeSamples=2,RpmTotal=300,RpmSamples=2,UpdatedAt=now};
db.ProductionHourlySummaries.Add(hour);
db.ProductionHourlySummaries.Add(new ProductionHourlySummary{MachineRefId=machineRefs["M5"],WorkOrderRefId=orderRefs["METRIC"],ProcessType=ProductionProcesses.AutoInsertMagnetRubber,BucketStart=now.AddHours(-1),PassAttempts=99,UpdatedAt=now});
db.ProductionDailySummaries.Add(new ProductionDailySummary{MachineRefId=machineRefs["M5"],WorkOrderRefId=orderRefs["METRIC"],ProcessType=ProductionProcesses.ActiveBalance,ProductionDate=now.ToOffset(TimeSpan.FromHours(7)).Date.AddDays(-1),PassAttempts=4,FailAttempts=2,Output=4,CycleTimeTotalSeconds=90,CycleTimeSamples=3,RpmTotal=600,RpmSamples=3,UpdatedAt=now});
await db.SaveChangesAsync();
var metric=(await MachinePeriodMetrics.ReadAsync(db,["M5"],ProductionProcesses.ActiveBalance,metricFrom,now,TimeSpan.FromHours(7),default))["M5"];
Check(metric.Total==9&&metric.Pass==6&&metric.Fail==3&&metric.Output==5,"machine summaries combine hourly/archive production and isolate the selected process");
Check(metric.AverageCycleTimeSeconds==24&&metric.AverageRpm==180,"summary averages weight sample counts rather than averaging averages");
Check(MachinePeriodMetrics.CanUse(metricFrom,now,now,TimeSpan.FromHours(7))&&!MachinePeriodMetrics.CanUse(metricFrom.AddMinutes(1),now,now,TimeSpan.FromHours(7)),"arbitrary partial-day requests retain exact raw-event metrics");
using(var metricCache=new MemoryCache(new MemoryCacheOptions())) {
    var query=new DashboardQueryService(db,metricCache,new FixedClock(now),Options.Create(new TimeOptions()));
    var summary=JsonSerializer.SerializeToElement(await query.GetMachineSummaryAsync("M5",new RotorMonitor.Api.Contracts.DashboardRangeParameters{Summary=true,From=metricFrom,To=now,ProcessType=ProductionProcesses.ActiveBalance},default));
    Check(summary.GetProperty("production").GetProperty("totalAttempts").GetInt32()==9,"machine detail uses period summaries through the real query service");
    var exact=JsonSerializer.SerializeToElement(await query.GetMachineSummaryAsync("M5",new RotorMonitor.Api.Contracts.DashboardRangeParameters{Summary=true,From=metricFrom.AddMinutes(1),To=now,ProcessType=ProductionProcesses.ActiveBalance},default));
    Check(exact.GetProperty("production").GetProperty("totalAttempts").GetInt32()==0,"partial-window detail executes the exact raw-event fallback");
    Check((await MesProductionSyncService.ReadLatestGroupsAsync(db,["METRIC"],default)).Count==0,"MES latest-group indexed query handles scopes without raw results");
    var directory=JsonSerializer.SerializeToElement(await query.GetMachinesAsync(new RotorMonitor.Api.Contracts.MachineDashboardQueryParameters{Summary=true,Search="M5",From=metricFrom,To=now,ProcessType=ProductionProcesses.ActiveBalance},default));
    Check(directory.GetProperty("items").GetArrayLength()==1&&directory.GetProperty("items")[0].GetProperty("Output").GetInt32()==5,"machine directory uses scoped summary metrics through its real paged endpoint service");
}

sealed class SnapshotGuard:DbCommandInterceptor {
    public int Reads;
    public List<string> Commands=new();
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData,InterceptionResult<DbDataReader> result,CancellationToken cancellationToken=default) {
        if(command.Transaction?.IsolationLevel!=IsolationLevel.RepeatableRead)
            throw new Exception("Overview reader escaped its RepeatableRead transaction.");
        Reads++;Commands.Add(command.CommandText);return ValueTask.FromResult(result);
    }
}
sealed class CountReads:DbCommandInterceptor {
    public int Reads;
    public List<string> Commands=new();
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData,InterceptionResult<DbDataReader> result,CancellationToken cancellationToken=default) {
        Reads++;Commands.Add(command.CommandText);return ValueTask.FromResult(result);
    }
}
sealed class MutationGuard:DbCommandInterceptor {
    public bool Locked;
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData eventData,InterceptionResult<int> result,CancellationToken cancellationToken=default) {
        if(command.CommandText.Contains("pg_advisory_xact_lock(741902"))Locked=true;
        if(command.CommandText.Contains("UPDATE production_issues")&&!Locked)throw new Exception("Issue mutation escaped the ingestion lock.");
        return ValueTask.FromResult(result);
    }
}
sealed class FixedClock(DateTimeOffset now):TimeProvider {public override DateTimeOffset GetUtcNow()=>now;}
