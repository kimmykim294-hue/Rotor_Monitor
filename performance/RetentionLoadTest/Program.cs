using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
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

// Dedicated test cluster only: deliberately never reads app connection strings.
var rows = int.Parse(args.SkipWhile(x=>x!="--rows").Skip(1).FirstOrDefault() ?? "1000000");
var seconds = int.Parse(args.SkipWhile(x=>x!="--seconds").Skip(1).FirstOrDefault() ?? "60");
var sharedWo=args.Contains("--shared-wo");
if(rows is < 100000 or > 18000000 || seconds is < 10 or > 300)throw new ArgumentException("Unsupported test size/duration.");
var tag=args.SkipWhile(x=>x!="--tag").Skip(1).FirstOrDefault() ?? "";
if(tag.Length>20 || tag.Any(x=>!char.IsAsciiLetterOrDigit(x)))throw new ArgumentException("Invalid fixture tag.");
var suffix=tag.Length==0?"":"_"+tag;
var name="rotor_retention_load_"+rows+suffix;
var connection=$"Host=127.0.0.1;Port=55441;Username=rotor_load;Database={name};Maximum Pool Size=100;Command Timeout=300;Timeout=10";
await using(var admin=new NpgsqlConnection("Host=127.0.0.1;Port=55441;Username=rotor_load;Database=postgres"))
{
    await admin.OpenAsync();
    await using var exists=new NpgsqlCommand("SELECT count(*) FROM pg_database WHERE datname=@name",admin);
    exists.Parameters.AddWithValue("name",name);
    if((long)(await exists.ExecuteScalarAsync())! == 0)
        await new NpgsqlCommand($"CREATE DATABASE {name}",admin).ExecuteNonQueryAsync();
}
RotorMonitorDbContext Db()=>new(new DbContextOptionsBuilder<RotorMonitorDbContext>().UseNpgsql(connection).Options);
await using(var schema=Db()){schema.Database.SetCommandTimeout(300);await schema.Database.MigrateAsync();}
Console.WriteLine($"Isolated cluster: 127.0.0.1:55441/{name}; target={rows:N0}");
await Fixture.SeedAsync(connection,rows,Db);
if(args.Contains("--prepare-only"))return;
if(sharedWo){await Fixture.SeedHistoryAsync(connection);await Fixture.RearmAsync(connection);}
if(args.Contains("--diagnose"))
{
    var probe=new QueryProbe();
    await using(var db=new RotorMonitorDbContext(new DbContextOptionsBuilder<RotorMonitorDbContext>().UseNpgsql(connection).AddInterceptors(probe).Options))
    {
        var method=typeof(RotorMonitor.Api.Endpoints.WorkOrderEndpoints).GetMethod("GetYieldAsync",BindingFlags.Static|BindingFlags.NonPublic)!;
        var timer=Stopwatch.StartNew();
        await (Task<IResult>)method.Invoke(null,new object[]{"LOAD-30",db,CancellationToken.None})!;
        Console.WriteLine($"YIELD total={timer.ElapsedMilliseconds}ms");
    }
    var plans=new List<object>();await using var sql=new NpgsqlConnection(connection);await sql.OpenAsync();
    foreach(var sample in probe.Samples)
    {
        await using var cmd=new NpgsqlCommand("EXPLAIN (ANALYZE,BUFFERS) "+sample.Sql,sql);
        foreach(var parameter in sample.Parameters)cmd.Parameters.Add((NpgsqlParameter)((ICloneable)parameter).Clone());
        var plan=new List<string>();await using var reader=await cmd.ExecuteReaderAsync();while(await reader.ReadAsync())plan.Add(reader.GetString(0));
        plans.Add(new{sample.Milliseconds,sample.Sql,plan});
        Console.WriteLine($"QUERY {sample.Milliseconds:F1}ms: {sample.Sql[..Math.Min(95,sample.Sql.Length)]} | {plan.LastOrDefault()}");
    }
    await File.WriteAllTextAsync(Path.Combine(Directory.GetCurrentDirectory(),"performance","retention-yield-plans.json"),JsonSerializer.Serialize(plans,new JsonSerializerOptions{WriteIndented=true}));
    return;
}
var services=new ServiceCollection();services.AddLogging();services.AddSignalR();
services.AddSingleton(TimeProvider.System);services.AddSingleton<PerformanceMetrics>();
services.Configure<RetentionOptions>(_=>{});services.Configure<TimeOptions>(_=>{});services.Configure<ShiftScheduleOptions>(_=>{});
services.AddDbContext<RotorMonitorDbContext>(x=>x.UseNpgsql(connection,o=>o.CommandTimeout(30)));
services.AddScoped<ShiftResolver>();services.AddScoped<ProductionResultService>();services.AddScoped<MachineRegistrationService>();
services.AddScoped<MachineProductionHistoryService>();services.AddScoped<MachineActivityTimelineService>();
services.AddScoped<ProductionHourlySummaryService>();services.AddScoped<ProductionIssueService>();services.AddScoped<WorkOrderAutoProvisionService>();
// Every foreground WO is seeded. Any unexpected external lookup fails locally.
services.AddScoped<ExternalWorkOrderClient>(_=>null!);
await using var provider=services.BuildServiceProvider();
async Task<string> Send(int machine,int serial)
{
    var process=machine<=50?ProductionProcesses.ActiveBalance:ProductionProcesses.AutoInsertMagnetRubber;
    var id=Guid.NewGuid();var mac=$"02B100{machine:X6}";
    var bucket=(machine*7+serial)%20;
    var result=bucket==0?"NG":bucket<3?"FAIL":"PASS";
    var request=new ProductionResultRequest(id,DateTimeOffset.UtcNow,
        new MachinePayload(mac,$"MC-{machine}",machine<=50?"BALANCING":"MAGNET_ASSY","LOAD_LINE",$"ST-{machine}","8660001",mac),
        new ProductionPayload($"LIVE-{(sharedWo?((machine-1)%50)/4+1:machine)}",$"LIVE-{id:N}","PART-LOAD","Synthetic part"),new("LOAD","1"),
        new ProductionResultPayload(result,12,null,machine<=50?new MeasurementsPayload(.12m,180,.15m,90,null,null,null,null,null,null,1500,2000,1000):null),
        null,new SourcePayload("LIVE-"+id.ToString("N"),null,null),process,process);
    await using var scope=provider.CreateAsyncScope();
    var accepted=await scope.ServiceProvider.GetRequiredService<ProductionResultService>().AcceptAsync(request,default);
    if(!accepted.Accepted || accepted.Duplicate)throw new Exception("Unexpected ingestion response.");
    return result;
}
// Warm EF translations and establish current machine/WO assignments using real ingestion.
for(var machine=1;machine<=100;machine++)await Send(machine,1);
var reports=new List<object>();
var failed=false;
foreach(var concurrent in new[]{false,true})
{
    var metrics=new ConcurrentDictionary<string,ConcurrentBag<double>>();
    var failures=new ConcurrentQueue<string>();var retentionReports=new ConcurrentQueue<object>();
    long attempted=0,accepted=0;
    var expectedCounts=new ConcurrentDictionary<string,long>();
    await using var before=Db();
    var originalCount=await before.ProductionResultEvents.LongCountAsync(x=>x.WorkOrderRefId>=1000000);
    var originalResults=await before.ProductionResultEvents.Where(x=>x.WorkOrderRefId>=1000000).GroupBy(x=>x.Result)
        .Select(g=>new{result=g.Key,count=g.Count()}).ToDictionaryAsync(x=>x.result,x=>x.count);
    var watch=Stopwatch.StartNew();
    Console.WriteLine($"MEASURE {(concurrent?"concurrent-retention":"baseline")} {seconds}s, 100 machines, target 20 results/s + 6 query readers");
    async Task Timed(string label,Func<Task> action)
    {
        var timer=Stopwatch.StartNew();
        try{await action();metrics.GetOrAdd(label,_=>new()).Add(timer.Elapsed.TotalMilliseconds);}
        catch(Exception ex){failures.Enqueue(label+": "+ex.GetBaseException().Message);}
    }
    var writers=Enumerable.Range(1,100).Select(async machine=>
    {
        await Task.Delay((machine-1)*50);
        var serial=0;
        while(watch.Elapsed.TotalSeconds<seconds)
        {
            var tick=Stopwatch.StartNew();Interlocked.Increment(ref attempted);
            await Timed("ingestion",async()=>{var output=await Send(machine,++serial);Interlocked.Increment(ref accepted);
                expectedCounts.AddOrUpdate(output,1,(_,n)=>n+1);});
            var delay=Math.Min(5000-(int)tick.ElapsedMilliseconds,(int)((seconds-watch.Elapsed.TotalSeconds)*1000));
            if(delay>0)await Task.Delay(delay);
        }
    });
    var yieldMethod=typeof(RotorMonitor.Api.Endpoints.WorkOrderEndpoints).GetMethod("GetYieldAsync",BindingFlags.Static|BindingFlags.NonPublic)!;
    var readers=Enumerable.Range(0,6).Select(async reader=>
    {
        var iteration=0;
        while(watch.Elapsed.TotalSeconds<seconds)
        {
            await Timed(reader<2?"overview_uncached":reader<4?"machines":"yield",async()=>
            {
                await using var db=Db();db.Database.SetCommandTimeout(30);
                using var cache=new MemoryCache(new MemoryCacheOptions());
                var process=reader%2==0?ProductionProcesses.ActiveBalance:ProductionProcesses.AutoInsertMagnetRubber;
                var dashboard=new DashboardQueryService(db,cache,TimeProvider.System,Options.Create(new TimeOptions()));
                if(reader<2)await dashboard.GetOverviewAsync(default,1,process);
                else if(reader<4)await dashboard.GetMachinesAsync(new MachineDashboardQueryParameters{ProcessType=process,PageSize=20},default);
                else
                {
                    var number="LOAD-"+(30+(iteration++%Math.Min(70,(rows+6999)/7000-30)));
                    var response=await (Task<IResult>)yieldMethod.Invoke(null,new object[]{number,db,CancellationToken.None})!;
                    if(((IStatusCodeHttpResult)response).StatusCode!=200)throw new Exception("Yield was unavailable.");
                }
            });
            await Task.Delay(500);
        }
    });
    var retention=Task.Run(async()=>
    {
        if(!concurrent)return;
        await Task.Delay(1500);
        for(var pass=0;pass<4 && watch.Elapsed.TotalSeconds<seconds;pass++)
            await Timed("retention_pass",async()=>
            {
                await using var db=Db();
                db.Database.SetCommandTimeout(30);
                var service=new RetentionMaintenanceService(db,Options.Create(new RetentionOptions()),Options.Create(new TimeOptions()),
                    TimeProvider.System,NullLogger<RetentionMaintenanceService>.Instance);
                var report=await service.RunOnceAsync(default);retentionReports.Enqueue(report);
                if(report.Blocked.Length>0)throw new Exception(string.Join(";",report.Blocked));
            });
    });
    await Task.WhenAll(writers.Concat(readers).Append(retention));watch.Stop();
    await using var after=Db();
    var stored=await after.ProductionResultEvents.LongCountAsync(x=>x.WorkOrderRefId>=1000000)-originalCount;
    var counts=await after.ProductionResultEvents.Where(x=>x.WorkOrderRefId>=1000000).GroupBy(x=>x.Result)
        .Select(g=>new{result=g.Key,count=g.Count()}).ToListAsync();
    if(stored!=accepted)failures.Enqueue($"Count mismatch: stored={stored}, accepted={accepted}");
    var resultDeltas=counts.ToDictionary(x=>x.result,x=>(long)x.count-originalResults.GetValueOrDefault(x.result));
    foreach(var output in new[]{"PASS","FAIL","NG"})
        if(resultDeltas.GetValueOrDefault(output)!=expectedCounts.GetValueOrDefault(output))failures.Enqueue("Result count mismatch: "+output);
    var reportObject=new{phase=concurrent?"concurrent_retention":"baseline",elapsedSeconds=watch.Elapsed.TotalSeconds,
        attempted,accepted,stored,achievedResultsPerSecond=accepted/(double)seconds,errors=failures.ToArray(),counts=resultDeltas,
        latencies=metrics.ToDictionary(x=>x.Key,x=>Stats.From(x.Value)),retention=retentionReports.ToArray()};
    reports.Add(reportObject);Console.WriteLine(JsonSerializer.Serialize(reportObject));
    failed |= !failures.IsEmpty;
}
await using(var final=Db())
{
    var raw=await final.ProductionResultEvents.LongCountAsync();
    var size=await final.Database.SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"").SingleAsync();
    var closed=await final.WorkOrderProcessSummaries.CountAsync(x=>x.Status=="ARCHIVED");
    var payload=new{date=DateTimeOffset.UtcNow,seededRows=rows,remainingRawRows=raw,databaseBytes=size,archivedScopes=closed,
        method="Actual C# application services + PostgreSQL; excludes HTTP/authentication, browser rendering and SignalR client delivery. Synthetic seed is loaded set-wise with triggers disabled only during fixture creation; all original indexes and triggers restored for measurements. Uncached overview queries are deliberately measured.",
        cluster="127.0.0.1:55441",database=name,fsync=true,synchronousCommit=true,machineCount=100,
        foregroundWorkOrders=sharedWo?13:100,
        archivedHistoryFixtureWorkOrders=sharedWo?7500:0,
        seedResultMix="85% PASS / 10% FAIL / 5% NG; unique SN per process",reports};
    var output=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../performance",$"retention-load-{rows}{suffix}{(sharedWo?"_shared":"")}.json"));
    await File.WriteAllTextAsync(output,JsonSerializer.Serialize(payload,new JsonSerializerOptions{WriteIndented=true}));
    Console.WriteLine("REPORT "+output);
}
Environment.ExitCode=failed?1:0;

record Stats(int Count,double P50,double P95,double P99,double Max)
{
    public static Stats From(IEnumerable<double> values)
    {
        var a=values.Order().ToArray();double P(double p)=>a.Length==0?0:Math.Round(a[Math.Min(a.Length-1,(int)Math.Ceiling(a.Length*p)-1)],2);
        return new(a.Length,P(.5),P(.95),P(.99),a.Length==0?0:Math.Round(a[^1],2));
    }
}
