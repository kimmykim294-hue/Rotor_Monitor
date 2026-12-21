using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.MES.Services;
using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Production.Services;
using RotorMonitor.Api.Endpoints;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;


internal sealed partial class MesFlowCheck : HttpMessageHandler, IHttpClientFactory
{
    private const string Model = "MES-FLOW-TEST";
    private const string Process = ProductionProcesses.ActiveBalance;
    private readonly List<string> sends = [];
    private bool accepted;
    private string? scenarioWo;
    private int scenarioTarget;
    private string[] scenarioGroups = [];
    private readonly HashSet<string> scenarioRecorded = [];
    private string? silentGroup;
    private bool failHistoryAfterSend;
    private bool historyFailed;
    private CancellationTokenSource? stopOnYield;
    private bool timeoutOnSend;
    private bool recommendationMissing;
    private bool recommendationQuantityInvalid;
    private int yieldReads;
    private int lineInfoReads;
    private int testDataReads;
    private bool lineLocked;
    private bool moFull;
    private string? fullResponse;
    private bool replaceStation;
    private bool moUnavailable;
    private int targetDetailCalls;

    private int? crashPort;
    public HttpClient CreateClient(string name) => name == "MesProductionWrite" && crashPort.HasValue
        ? new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        : new HttpClient(this, disposeHandler: false)
    {
        BaseAddress = new Uri("http://mes-test.invalid/")
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/mes/get-mo-pass-yield")
        {
            Interlocked.Increment(ref yieldReads);
            stopOnYield?.Cancel();
            token.ThrowIfCancellationRequested();
        }
        if (path == "/mes/tdc/get-line-info") Interlocked.Increment(ref lineInfoReads);
        if (path == "/mes/get-test-data") Interlocked.Increment(ref testDataReads);
        if (path.StartsWith("/workorder/") && path.EndsWith("/detail"))
        {
            if (request.Headers.Authorization?.Parameter != "dashboard-test")
                return Reply(HttpStatusCode.Unauthorized, "{}");
            if (path.Contains("/PART-LIMIT/")) targetDetailCalls++;
            return Reply(HttpStatusCode.OK, """{"items":[{"partNo":"LIMIT-F","planQty":2.0},{"partNo":"LIMIT-R","planQty":4}]}""");
        }
        if (scenarioWo != null && path.StartsWith("/workorder/workorders/recommend/"))
            return Reply(HttpStatusCode.OK, recommendationMissing ? "[]" :
                JsonSerializer.Serialize(new[] { new { workOrderNo = scenarioWo, requiredQty = recommendationQuantityInvalid ? (int?)null : scenarioTarget } }));
        if (scenarioWo == "HISTORY-ONLY" && path == "/mes/get-mo-pass-yield")
            return Reply(HttpStatusCode.OK, JsonSerializer.Serialize(new { data = new[] { new { model_NAME = Model, group_NAME = "ROTOR1", pass_QTY = 1 } } }));
        if (scenarioWo != null && path == "/mes/get-mo-pass-yield")
        {
            if (failHistoryAfterSend && scenarioRecorded.Count > 0 && !historyFailed)
            { historyFailed = true; return Reply(HttpStatusCode.ServiceUnavailable, "{}"); }
            return Reply(HttpStatusCode.OK, JsonSerializer.Serialize(new { success = true,
                data = scenarioRecorded.Select(group => new { model_NAME = Model, group_NAME = group, pass_QTY = (scenarioWo.StartsWith("PROFILE-") && group == silentGroup ? 7 : sends.Count(x => x.StartsWith(scenarioWo + "-") && x.Contains("/" + group + "/"))).ToString() }).ToArray() }));
        }
        if (scenarioWo != null && path == "/mes/tdc/get-line-info")
            return Reply(HttpStatusCode.OK, JsonSerializer.Serialize(scenarioGroups.Select(group => new
                { LINE_NAME = "STF_08", SECTION_NAME = "ROTOR", GROUP_NAME = group, STATION_NAME = replaceStation || scenarioWo == "PROFILE-STATION" ? "NEW-STATION" : group }).ToArray()));
        if (scenarioWo?.StartsWith("FIX-") == true && scenarioWo != "FIX-ROUTE" && path == "/mes/get-test-data")
            return Reply(HttpStatusCode.OK, JsonSerializer.Serialize(new { success = true,
                data = scenarioRecorded.Select(g => new { MO_NUMBER = scenarioWo, SERIAL_NUMBER = scenarioWo + "-0",
                    GROUP_NAME = g, LINE_NAME = "STF_08", STATION_NAME = g, RESULT = "PASS" }) }));
        if (scenarioWo == "TWIN-EMPTY-DELAY" && path == "/mes/get-test-data" && scenarioRecorded.Count>0)
            return Reply(HttpStatusCode.OK, """{"success":true,"data":[{"MO_NUMBER":"TWIN-EMPTY-DELAY","SERIAL_NUMBER":"TWIN-EMPTY-DELAY-F-0","GROUP_NAME":"ROTOR_BALANCE_F","LINE_NAME":"STF_08","STATION_NAME":"ROTOR_BALANCE_F","RESULT":"PASS"}]}""");
        if (scenarioWo == "PROFILE-MISS" && path == "/mes/get-test-data")
            return Reply(HttpStatusCode.OK,JsonSerializer.Serialize(new { success=true,data=new[] { new {
                MO_NUMBER=scenarioWo, SERIAL_NUMBER=scenarioWo+"-0", MODEL_NAME=Model, GROUP_NAME="ROTOR1",
                LINE_NAME="STF_08",STATION_NAME="ROTOR1",RESULT="PASS" }}}));
        if (scenarioWo == "RECORDED-MISSING" && path == "/mes/get-test-data" && scenarioRecorded.Contains("ROTOR_BALANCE_F"))
            return Reply(HttpStatusCode.OK,JsonSerializer.Serialize(new { success=true, data=new[] {"BALANCING","ROTOR_BALANCE_F"}
                .Select(group => new { MO_NUMBER=scenarioWo, SERIAL_NUMBER=scenarioWo+"-F-0", MODEL_NAME=Model,
                    GROUP_NAME=group, LINE_NAME="STF_08", STATION_NAME=group, RESULT="PASS" }) }));
        if (scenarioWo?.StartsWith("RECORDED-")==true && path == "/mes/get-test-data" && sends.Any(x=>x.StartsWith(scenarioWo+"-")))
            return Reply(HttpStatusCode.OK,JsonSerializer.Serialize(new { success=true,data=new[] { new {
                MO_NUMBER=scenarioWo, SERIAL_NUMBER=scenarioWo+"-F-0", MODEL_NAME=Model, GROUP_NAME="BALANCING",
                LINE_NAME="STF_08",STATION_NAME="BALANCING",RESULT="PASS" }}}));
        if (scenarioWo == "OLD-RECORDED" && path == "/mes/get-test-data" && sends.Any(x => x.StartsWith("OLD-RECORDED-")))
            return Reply(HttpStatusCode.OK, """{"success":true,"data":[{"MO_NUMBER":"OLD-RECORDED","SERIAL_NUMBER":"OLD-RECORDED-F-0","GROUP_NAME":"BALANCING","LINE_NAME":"STF_08","STATION_NAME":"BALANCING","RESULT":"PASS"}]}""");
        if (scenarioWo == "RESUME" && path == "/mes/get-test-data")
            return Reply(HttpStatusCode.OK, """{"success":true,"data":[{"MO_NUMBER":"RESUME","SERIAL_NUMBER":" resume-1 ","GROUP_NAME":"BALANCING"}]}""");
        if (scenarioWo == "FIX-ROUTE" && path == "/mes/get-test-data")
            return Reply(HttpStatusCode.OK, scenarioRecorded.Count == 0 ? """{"success":true,"data":[]}""" :
                """{"success":true,"data":[{"MO_NUMBER":"FIX-ROUTE","SERIAL_NUMBER":"FIX-ROUTE-0","GROUP_NAME":"ROTOR1","LINE_NAME":"STF_08","STATION_NAME":"ROTOR1","RESULT":"PASS"}]}""");
        if (scenarioWo == "HISTORY-ERROR" && path == "/mes/get-test-data")
            return Reply(HttpStatusCode.BadGateway, """{"error":"History server unavailable","token":"DO_NOT_DISPLAY"}""");
        if (scenarioWo == "HISTORY-TIMEOUT" && path == "/mes/get-test-data")
            throw new TaskCanceledException();
        if (scenarioWo == "HISTORY-ONLY" && path == "/mes/get-test-data")
            return Reply(HttpStatusCode.OK, """
                {"success":true,"data":[
                {"MO_NUMBER":"HISTORY-ONLY","SERIAL_NUMBER":"HISTORY-ONLY-0","GROUP_NAME":"ROTOR1","LINE_NAME":"STF_08","STATION_NAME":"ROTOR1","RESULT":"PASS"},
                {"MO_NUMBER":"HISTORY-ONLY","SERIAL_NUMBER":"HISTORY-ONLY-1","GROUP_NAME":"ROTOR1","LINE_NAME":"STF_08","STATION_NAME":"ROTOR1","RESULT":"FAIL"},
                {"MO_NUMBER":"HISTORY-ONLY","SERIAL_NUMBER":"HISTORY-ONLY-2","GROUP_NAME":"OTHER","LINE_NAME":"STF_08","STATION_NAME":"OTHER","RESULT":"PASS"}]}
                """);
        if (scenarioWo == "BARCODE-CHECK" && path == "/mes/get-test-data")
            return Reply(HttpStatusCode.OK, """
                {"success":true,"data":[{"MO_NUMBER":"BARCODE-CHECK","SERIAL_NUMBER":"BARCODE-CHECK-0",
                "GROUP_NAME":"ROTOR1","LINE_NAME":"STF_08","STATION_NAME":"ROTOR1","RESULT":"PASS"}]}
                """);
        if (scenarioWo == "TWIN-CONFLICT" && path == "/mes/get-test-data")
            return Reply(HttpStatusCode.OK, """
                {"success":true,"data":[
                {"MO_NUMBER":"TWIN-HISTORY","SERIAL_NUMBER":"CONFLICT-1","GROUP_NAME":"ROTOR_BALANCE_F"},
                {"MO_NUMBER":"TWIN-HISTORY","SERIAL_NUMBER":"CONFLICT-1","GROUP_NAME":"ROTOR_BALANCE_R"}]}
                """);
        if (scenarioWo == "TWIN-HISTORY" && path == "/mes/get-test-data")
            return Reply(HttpStatusCode.OK, """
                {"success":true,"data":[{"MO_NUMBER":"TWIN-HISTORY","SERIAL_NUMBER":"OLDER-F",
                "GROUP_NAME":"ROTOR_BALANCE","PART_NO":"PART-F"},
                {"MO_NUMBER":"TWIN-HISTORY","SERIAL_NUMBER":"OLDER-F","GROUP_NAME":"ROTOR_BALANCE"},
                {"MO_NUMBER":"TWIN-HISTORY","SERIAL_NUMBER":"UNMATCHED","GROUP_NAME":"ROTOR_BALANCE"},
                {"MO_NUMBER":"TWIN-HISTORY","SERIAL_NUMBER":"IGNORE","GROUP_NAME":"MAIN_ROTOR_FEED"}]}
                """);
        if (scenarioWo != null && path == "/mes/get-test-data")
            return Reply(HttpStatusCode.OK, """{"success":true,"data":[]}""");
        if (path == "/workorder/workorders/recommend/3816968500M")
            return Reply(HttpStatusCode.OK, """
                [
                    {"workOrderNo":"OTHER-WO","requiredQty":16},
                    {"workOrderNo":"36226017896","model":"AFB0512HHD-DE06","requiredQty":4000,"remainingQty":3999}
                ]
                """);
        if (path == "/auth/mes-login")
            return Reply(HttpStatusCode.OK, JsonSerializer.Serialize(new
            {
                token = "test", isActive = true, employeeId = "TEST", expiresAt = DateTimeOffset.UtcNow.AddHours(1)
            }));
        if (path == "/mes/get-mo-pass-yield")
            return Reply(HttpStatusCode.OK, accepted
                ? """{"data":[{"model_NAME":"MES-FLOW-TEST","group_NAME":"ROTOR_BALANCE","pass_QTY":1,"fail_QTY":0}]}"""
                : """{"data":[]}""");
        if (path == "/mes/tdc/get-line-info")
            return Reply(HttpStatusCode.OK, """
                [
                  {"LINE_NAME":"STF_08","SECTION_NAME":"WHOLELINE","GROUP_NAME":"BALANCING","STATION_NAME":"BALANCING"},
                  {"LINE_NAME":"STF_08","SECTION_NAME":"WHOLELINE","GROUP_NAME":"BALANCING","STATION_NAME":"BALANCING01"},
                  {"LINE_NAME":"STF_08","SECTION_NAME":"ROTOR","GROUP_NAME":"ROTOR_BALANCE","STATION_NAME":"FIRST"},
                  {"LINE_NAME":"STF_08","SECTION_NAME":"ROTOR","GROUP_NAME":"ROTOR_BALANCE","STATION_NAME":"AAA"}
                ]
                """);
        if (path != "/trial") throw new InvalidOperationException($"Unexpected MES endpoint {path}.");
        using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        var fields = json.RootElement.GetProperty("routingData").EnumerateArray().Single().GetString()!.Split('}');
        if (request.Headers.Authorization != null || request.Headers.Contains("Cookie") ||
            (scenarioWo=="NO-LOGIN" && fields[9]!="OP-782"))
            throw new Exception("Unexpected credentials or operator on production POST.");
        if (scenarioWo == "TWIN-RESTART" && fields[5] == "ROTOR_BALANCE_R")
            throw new InvalidOperationException("Simulated interruption before transmitting the second request.");
        sends.Add($"{fields[0]}/{fields[5]}/{fields[6]}/{fields[8]}");
        if (lineLocked)
            return Reply(HttpStatusCode.BadRequest, """{"error":"LINE AND MODEL LOCKED - Rule of group accumulative failure triggered, 3 times in 1 Hours"}""");
        if (scenarioWo != null)
        {
            if (scenarioWo == "PROFILE-STATION" && fields[6] == "ROTOR2")
                return Reply(HttpStatusCode.BadRequest, "Invalid station");
            if ((scenarioWo == "GROUP-FULL" || fields[0] == "PROFILE-FULL-1") && fields[5] == "ROTOR1")
                return Reply(HttpStatusCode.BadRequest, "Work Order Full");
            if (scenarioWo == "TWIN-INTERRUPT" && fields[5] == "ROTOR_BALANCE_R")
                throw new TaskCanceledException("Interrupted second destination");
            if (scenarioWo == "FIX-REJECT" && fields[5] == "ROTOR1")
                return Reply(HttpStatusCode.BadRequest, """{"error":"Invalid group"}""");
            if (scenarioWo.StartsWith("TWIN-") && !scenarioGroups.Contains(fields[5]))
                return Reply(HttpStatusCode.BadRequest, """{"error":"Group unavailable on this line"}""");
            if (timeoutOnSend) throw new TaskCanceledException("Simulated MES timeout");
            if (fullResponse != null) return Reply(HttpStatusCode.BadRequest, fullResponse);
            if (moFull) return Reply(HttpStatusCode.OK, """{"result":"OK","description":"MO_HAS_FULL"}""");
            if (moUnavailable) return Reply(HttpStatusCode.BadRequest, """{"error":"FAIL:MO IS NOT INLINE OR CLOSED"}""");
            if (scenarioWo!="RECORDED-MISSING" && fields[5] != silentGroup && !scenarioWo.StartsWith("TWIN-EMPTY-") && (scenarioWo!="TWIN-MANY" || fields[5]=="ROTOR_BALANCE_F")) scenarioRecorded.Add(fields[5]);
            return Reply(HttpStatusCode.OK, """{"result":"OK","description":"N/A"}""");
        }
        if (fields[5] == "BALANCING") return Reply(HttpStatusCode.BadRequest, """{"result":"ERROR"}""");
        accepted = true;
        return Reply(HttpStatusCode.OK, """{"result":"OK","description":"OK"}""");
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private sealed class ProbeClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ProbeHandler : HttpMessageHandler
    {
        public int Calls;
        public bool Offline;
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Interlocked.Increment(ref Calls) <= 3 || Offline) return Reply(HttpStatusCode.ServiceUnavailable, "{}");
            await Release.Task.WaitAsync(token);
            return Reply(HttpStatusCode.OK, "{}");
        }
    }

    private static async Task CheckCircuitAsync()
    {
        var clock = new ProbeClock();
        var traffic = new MesTraffic(Microsoft.Extensions.Options.Options.Create(new RotorMonitor.Api.Options.JobControlOptions()), clock);
        using var probe = new ProbeHandler();
        using var client = new HttpClient(new MesTrafficHandler(traffic) { InnerHandler = probe });
        async Task<bool> Call()
        {
            try { using var response = await client.GetAsync("http://mes-test.invalid/health"); return response.IsSuccessStatusCode; }
            catch (MesPausedException) { return false; }
        }
        await Call(); await Call(); await Call();
        if (!traffic.Paused || await Call() || probe.Calls != 3) throw new Exception("Circuit failed to pause.");
        clock.Now = clock.Now.AddSeconds(31);
        var calls = Enumerable.Range(0,8).Select(_ => Call()).ToArray();
        probe.Release.SetResult();
        if ((await Task.WhenAll(calls)).Count(x => x) != 1 || probe.Calls != 4 || traffic.Paused || !await Call())
            throw new Exception("Half-open circuit must permit only one probe before recovery.");
        Console.WriteLine("PASS: three failures pause transport, one concurrent probe, normal recovery.");
        probe.Offline = true;
        await Call(); await Call(); await Call();
        var start = probe.Calls;
        for (var second = 1; second < 7200; second++)
        {
            clock.Now = clock.Now.AddSeconds(1);
            if (await Call()) throw new Exception("Offline call reported success.");
        }
        if (probe.Calls - start != 239) throw new Exception("Unexpected outage probe count.");
        clock.Now = clock.Now.AddSeconds(1);
        probe.Offline = false;
        if (!await Call() || traffic.Paused) throw new Exception("Failed to recover after two hours.");
        Console.WriteLine("PASS: simulated 2-hour MES outage, 239 probes, automatic recovery.");
    }

    public static async Task RunAsync(NpgsqlConnectionStringBuilder settings,
        Func<RotorMonitorDbContext, ProductionResultService> ingestion)
    {
        settings.Database = "mes_flow_" + Guid.NewGuid().ToString("N");
        var receipts = Path.Combine(Path.GetTempPath(), settings.Database);
        using var fake = new MesFlowCheck();
        var protection = new EphemeralDataProtectionProvider();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MesArchive:TrialSendUrl"] = "http://mes-test.invalid/trial",
            ["MesArchive:TrialReceiptDirectory"] = receipts
        }).Build();
        var services = new ServiceCollection();
        services.AddDbContext<RotorMonitorDbContext>(options => options.UseNpgsql(settings.ConnectionString));
        services.AddScoped(provider => new MesSessionStore(provider.GetRequiredService<RotorMonitorDbContext>(),
            fake, protection, TimeProvider.System));
        services.AddScoped(provider => new ModelProfileService(provider.GetRequiredService<RotorMonitorDbContext>(),
            provider.GetRequiredService<MesSessionStore>(), fake, TimeProvider.System, config));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
        try
        {
            await db.Database.MigrateAsync();
            var now = DateTimeOffset.UtcNow;
            const string wo = "36226017896";
            await scope.ServiceProvider.GetRequiredService<MesSessionStore>().LoginAsync("test", "test",
                new DefaultHttpContext(), default, "test", now.AddHours(1));
            db.WorkOrders.Add(new() { WorkOrderNumber = wo, Model = Model, TargetQty = 100, CreatedAt = now, UpdatedAt = now });
            foreach (var group in new[] { "BALANCING", "ROTOR_BALANCE", "ROTOR1", "ROTOR2", "ROTOR3", "ROTOR_BALANCE_F", "ROTOR_BALANCE_R" })
                db.MesGroupCatalog.Add(new() { GroupName = group, ProcessType = Process, Status = "ACTIVE", CreatedAt = now, UpdatedAt = now });
            await db.SaveChangesAsync();
            var ingest = ingestion(db);
            var pass = new ProductionResultRequest(Guid.NewGuid(), now,
                JsonSerializer.Deserialize<MachinePayload>("""{"machineName":"TEST","lineName":"STF_08","operatorId":"TEST","macAddress":"02-11-22-33-44-55"}""", JsonSerializerOptions.Web)!,
                new ProductionPayload(wo, "PASS-1", "3816968500M", "ROTOR ASSY MES-FLOW-TEST"),
                new ProductionResultPayload("PASS", 10, null, null), Process);
            if (RotorMonitor.Api.Validation.ProductionResultRequestValidator.Validate(pass) is { } validationError)
                throw new Exception(validationError);
            if (Environment.GetCommandLineArgs().Contains("--machine-burst"))
            {
                const int count = 200;
                await db.WorkOrders.ExecuteUpdateAsync(set => set.SetProperty(w => w.TargetQty, 10000));
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                using var permits = new SemaphoreSlim(32);
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                async Task<double> Produce(int i)
                {
                    var request = pass with { EventId = Guid.NewGuid(),
                        Machine = pass.Machine with { MachineName = $"TEST-{i}", MacAddress = $"02-11-22-33-44-{i:X2}" },
                        Production = pass.Production with { SerialNumber = $"BURST-{i}" } };
                    await gate.Task;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    await permits.WaitAsync(timeout.Token);
                    try
                    {
                        await using var local = provider.CreateAsyncScope();
                        var service = ingestion(local.ServiceProvider.GetRequiredService<RotorMonitorDbContext>());
                        if (!(await service.AcceptAsync(request, timeout.Token)).Accepted) throw new Exception($"Rejected {i}");
                        if (!(await service.AcceptAsync(request, timeout.Token)).Duplicate) throw new Exception($"Replay {i}");
                    }
                    finally { permits.Release(); }
                    return watch.Elapsed.TotalMilliseconds;
                }
                var burst = Enumerable.Range(1,count).Select(Produce).ToArray();
                gate.SetResult();
                var elapsed = await Task.WhenAll(burst);
                Array.Sort(elapsed);
                if (await db.Machines.CountAsync() != count || await db.ProductionResultEvents.CountAsync() != count ||
                    await db.Database.SqlQueryRaw<int>("""SELECT count(*)::integer AS "Value" FROM mes_delivery""").SingleAsync() != count ||
                    (await db.WorkOrderProcessSummaries.SingleAsync()).CurrentPassQty != count)
                    throw new Exception("Machine, result, queue or counter mismatch");
                Console.WriteLine($"PASS: {count} concurrent machines, 32 permits, one WO, {count} duplicate retries, p95 including retry {elapsed[189]:F1} ms.");
                return;
            }
            await ingest.AcceptAsync(pass, default);
            if (Environment.GetCommandLineArgs().Contains("--crash-http"))
            {
                await CheckCrashAsync(settings, db, provider, fake);
                return;
            }
            var heartbeat = JsonSerializer.Deserialize<HeartbeatRequest>(
                """{"macAddress":"02:11:22:33:44:55","status":"RUN"}""", JsonSerializerOptions.Web)!;
            var legacyHeartbeat = JsonSerializer.Deserialize<HeartbeatRequest>(
                """{"machineId":"OLD-NAME","macAddress":"02:11:22:33:44:55","status":"RUN"}""", JsonSerializerOptions.Web)!;
            if (legacyHeartbeat != heartbeat || JsonSerializer.SerializeToElement(heartbeat, JsonSerializerOptions.Web).TryGetProperty("machineId", out _))
                throw new Exception("Heartbeat must ignore the legacy ID and omit it from its contract.");
            if (MachineService.Validate(heartbeat) != null || MachineService.Validate(heartbeat with { MacAddress="MC-9999" }) == null)
                throw new Exception("Heartbeat validation must require only a valid MAC and status.");
            var registration = new MachineRegistrationService(db,TimeProvider.System);
            await registration.RegisterFromHeartbeatAsync(heartbeat.MachineName,heartbeat.MacAddress,null,null,Process,now,default);
            if (await db.Machines.CountAsync() != 1 || !await db.Machines.AnyAsync(m=>m.MachineId=="021122334455" && m.MachineName=="TEST"))
                throw new Exception("MAC-only heartbeat must keep the existing machine and display name.");
            Console.WriteLine("PASS: result and heartbeat without machineId share one MAC.");
            var profiles = scope.ServiceProvider.GetRequiredService<ModelProfileService>();
            var targets = JsonSerializer.SerializeToElement(await profiles.PartTargetsAsync(wo, ["3816968500M"], default,
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "test")));
            if (!targets.TryGetProperty("3816968500M", out var target) || target.GetInt32() != 4000)
                throw new Exception("Part targets must use requiredQty from the matching work order.");
            Console.WriteLine("PASS: recommendation URL and requiredQty for the matching work order.");
            await ingest.AcceptAsync(pass with { EventId = Guid.NewGuid(), Production = pass.Production with { SerialNumber = "FAIL-1" },
                BalanceResult = pass.BalanceResult with { Result = "FAIL" } }, default);
            await ingest.AcceptAsync(pass with { EventId = Guid.NewGuid(), Production = pass.Production with { SerialNumber = "NG-1" },
                BalanceResult = pass.BalanceResult with { Result = "NG" } }, default);
            async Task<string[]> States() => await db.Database.SqlQueryRaw<string>(
                """SELECT state AS "Value" FROM mes_delivery_read ORDER BY result_id""").ToArrayAsync();
            if (!(await States()).SequenceEqual(["WAITING_PROFILE", "WAITING_PROFILE", "EXCLUDED_NG"]))
                throw new Exception("Unexpected ingestion states.");
            using var worker = new MesDeliveryWorker(provider.GetRequiredService<IServiceScopeFactory>(),
                Microsoft.Extensions.Options.Options.Create(new RotorMonitor.Api.Options.JobControlOptions()),
                new SystemJobMonitor(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
                    NullLogger<SystemJobMonitor>.Instance),
                NullLogger<MesDeliveryWorker>.Instance);
            var deliver = typeof(MesDeliveryWorker).GetMethod("DeliverNextAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Task<bool> Next(bool prepareOnly = false) => (Task<bool>)deliver.Invoke(worker,
                [now.AddMinutes(5), CancellationToken.None, prepareOnly])!;
            fake.lineLocked = true;
            if (!await Next(true) || await Next(true) || await Next() || fake.sends.Count != 1)
                throw new Exception("MES lock did not pause both worker passes.");
            if (!await db.Database.SqlQueryRaw<bool>("""
                SELECT retry_count=1 AND next_retry_at=mes_next_hour(locked_at)
                    AND mes_next_hour('2026-12-16 09:00:00+07')='2026-12-16 10:00:00+07'
                    AND mes_next_hour('2026-12-16 08:59:59+07')='2026-12-16 09:00:00+07'
                    AND mes_retention_start((SELECT "Id" FROM work_orders LIMIT 1),process,now()) IS NULL AS "Value"
                FROM mes_delivery_locks
                """).SingleAsync()) throw new Exception("Invalid lock timing or retention gate.");
            var queueMethod = typeof(RotorMonitor.Api.Endpoints.SystemJobEndpoints).GetMethod("GetMesDeliveryQueueAsync",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            async Task<long> FirstQueued(bool newest)
            {
                var response = await (Task<Microsoft.AspNetCore.Http.IResult>)queueMethod.Invoke(null,
                    [db, 1, 1, newest, CancellationToken.None])!;
                var value = ((Microsoft.AspNetCore.Http.IValueHttpResult)response).Value;
                var item = JsonSerializer.SerializeToElement(value, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                    .GetProperty("items")[0];
                if (item.GetProperty("state").GetString() != "LINE_LOCKED") throw new Exception("Queue missed line lock.");
                return item.GetProperty("resultId").GetInt64();
            }
            if (await FirstQueued(false) == await FirstQueued(true) ||
                (await MesDeliveryHealth.ReadAsync(db, now, default)).LineLocked != 1)
                throw new Exception("Queue sort or health aggregation failed.");
            Console.WriteLine("PASS: queue sort across pages and WO lock aggregation.");
            var lockDashboard = new DashboardQueryService(db, null!, TimeProvider.System,
                Microsoft.Extensions.Options.Options.Create(new RotorMonitor.Api.Options.TimeOptions()));
            var jsonWeb = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            var card = JsonSerializer.SerializeToElement(await lockDashboard.GetWorkOrdersAsync(
                new WorkOrderDashboardQueryParameters { ProcessType = Process }, default), jsonWeb)
                .GetProperty("items").EnumerateArray().Single();
            var log = JsonSerializer.SerializeToElement(await new ResultQueryService(db).GetByWorkOrderAsync(
                wo, new ResultQueryParameters { ProcessType = Process, MacAddress="02:11:22:33:44:55" }, default), jsonWeb);
            var detail = JsonSerializer.SerializeToElement(await new ResultQueryService(db).GetByEventIdAsync(pass.EventId,default),jsonWeb);
            foreach (var value in new[] { JsonSerializer.SerializeToElement(pass.Machine,jsonWeb),
                log.GetProperty("items")[0], detail.GetProperty("machine") })
                if (value.TryGetProperty("machineId",out _) ||
                    MachineRegistrationService.NormalizeMacAddress(value.GetProperty("macAddress").GetString())!="021122334455")
                    throw new Exception("Production results must expose only macAddress as the device identifier.");
            if (card.GetProperty("mesLock").GetProperty("outstanding").GetInt32() != 2 ||
                log.GetProperty("items").EnumerateArray().Count(x =>
                    x.GetProperty("mesStatus").GetString() == "WAITING_MES_UNLOCK") != 2)
                throw new Exception("WO and trace views must only mark deliverable rows waiting.");
            // A lock for another process of this WO must survive the Balance probe.
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO mes_delivery_locks(wo,process,locked_at,last_attempt_at,next_retry_at,retry_count,last_response)
                SELECT wo,2,locked_at,last_attempt_at,next_retry_at,retry_count,last_response FROM mes_delivery_locks
                """);
            async Task AdvanceHour() => await db.Database.ExecuteSqlRawAsync(
                "UPDATE mes_delivery_locks SET next_retry_at=now()-interval '1 second' WHERE process=1");
            await AdvanceHour();
            var probes = await Task.WhenAll(Enumerable.Range(0,8).Select(_ => Next()));
            if (probes.Count(x => x) != 1 || fake.sends.Count != 2 || await Next()
                || !await db.Database.SqlQueryRaw<bool>("""SELECT retry_count=2 AS "Value" FROM mes_delivery_locks WHERE process=1""").SingleAsync())
                throw new Exception("Concurrent lanes must reserve exactly one retry per locked scope.");
            fake.lineLocked = false;
            fake.sends.Clear();
            await AdvanceHour();
            if (!await Next() || fake.sends.Count != 1 || await Next() || await Next(true))
                throw new Exception("A different route rejection cannot release the lock or bypass the hourly limit.");
            await AdvanceHour();
            if (!await Next() || await db.Database.SqlQueryRaw<bool>(
                """SELECT EXISTS(SELECT FROM mes_delivery_locks WHERE process=1) AS "Value" """).SingleAsync())
                throw new Exception("A confirmed probe must release the lock.");
            if (await db.Database.ExecuteSqlRawAsync("DELETE FROM mes_delivery_locks WHERE process=2") != 1)
                throw new Exception("Balance must not release the Insert lock.");
            Console.WriteLine("PASS: MES lock persisted, hourly boundary, 8 parallel lanes, re-lock, successful unlock.");
            if (!await Next(true))
                throw new Exception("Expected profile preparation before the hourly delivery.");
            if (!(await States()).SequenceEqual(["SENT", "QUEUED", "EXCLUDED_NG"]) || fake.sends.Count != 2)
                throw new Exception("Preparation must trial one piece and queue subsequent pieces.");
            if (!await Next() || await Next())
                throw new Exception("Expected one queued delivery and an empty queue.");
            if (!(await States()).SequenceEqual(["SENT", "SENT", "EXCLUDED_NG"]) ||
                !fake.sends.SequenceEqual(["PASS-1/BALANCING/BALANCING/PASS",
                    "PASS-1/ROTOR_BALANCE/FIRST/PASS", "FAIL-1/ROTOR_BALANCE/FIRST/FAIL"]))
                throw new Exception($"Unexpected send sequence: {string.Join(", ", fake.sends)}. States: {string.Join(", ", await States())}");
            Console.WriteLine("PASS: ingestion, rejected group, first station, profile confirmation, queued delivery, NG exclusion and no duplicate send.");
            using var archiveCache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
            var archive = new MesArchiveService(db, fake, archiveCache,
                scope.ServiceProvider.GetRequiredService<MesSessionStore>(),
                Microsoft.Extensions.Options.Options.Create(new RotorMonitor.Api.Options.MesArchiveOptions()),
                Microsoft.Extensions.Options.Options.Create(new RotorMonitor.Api.Options.TimeOptions()),
                NullLogger<MesArchiveService>.Instance);
            var archiveScopes = JsonSerializer.SerializeToElement(await archive.GetScopeAsync(wo, default),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("scopes").EnumerateArray().ToArray();
            if (archiveScopes.Length != 1 || archiveScopes[0].GetProperty("groupName").GetString() != "ROTOR_BALANCE" ||
                archiveScopes[0].GetProperty("stationName").GetString() != "FIRST" ||
                archiveScopes[0].GetProperty("resultCount").GetInt64() != 2)
                throw new Exception("Archive scope must use the confirmed delivery destination.");
            Console.WriteLine("PASS: archive scope uses the confirmed MES destination by result ID.");

            async Task Scenario(string order, int target, int partTarget, string[] groups, int pieces, string? ignored = null, bool historyFailure = false)
            {
                fake.scenarioWo = order; fake.scenarioTarget = partTarget; fake.scenarioGroups = groups;
                fake.scenarioRecorded.Clear(); fake.silentGroup = ignored;
                fake.failHistoryAfterSend = historyFailure; fake.historyFailed = false;
                db.WorkOrders.Add(new() { WorkOrderNumber = order, Model = Model, TargetQty = target, CreatedAt = now, UpdatedAt = now });
                await db.SaveChangesAsync();
                for (var index = 0; index < pieces; index++)
                    await ingest.AcceptAsync(pass with { EventId = Guid.NewGuid(), Production = pass.Production with
                        { WorkOrder = order, SerialNumber = $"{order}-{index}" } }, default);
            }
            Task<string[]> OrderStates(string order) => db.Database.SqlQuery<string>($"""
                SELECT state AS "Value" FROM mes_delivery_read WHERE wo={order} ORDER BY result_id
                """).ToArrayAsync();

            if (Environment.GetCommandLineArgs().Contains("--database-soak"))
            {
                await Scenario("SOAK", 100000, 100000, ["ROTOR1"], 0);
                await fake.DatabaseSoakAsync(settings, db, ingestion, pass, receipts, () =>
                    (Task<bool>)deliver.Invoke(worker, [DateTimeOffset.UtcNow.AddMinutes(5), CancellationToken.None, false])!);
                return;
            }
            if (Environment.GetCommandLineArgs().Contains("--no-login"))
            {
                await Scenario("NO-LOGIN",10,10,["BALANCING"],3);
                await db.ProductionResultEvents.Where(x=>x.SerialNumber.StartsWith("NO-LOGIN-"))
                    .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.OperatorId,"OP-782"));
                var initial = fake.sends.Count;
                await Next();
                var readsBeforeLogout = fake.yieldReads;
                await db.MesSessionLeases.ExecuteDeleteAsync();
                await Next();
                await db.ProductionResultEvents.Where(x=>x.SerialNumber=="NO-LOGIN-2")
                    .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.OperatorId,(string?)null));
                await Next();
                var actual = await OrderStates("NO-LOGIN");
                if (!actual.SequenceEqual(["SENT","SENT","NEEDS_REVIEW"]) ||
                    fake.sends.Count != initial+2 || fake.yieldReads!=readsBeforeLogout)
                    throw new Exception($"Invalid sessionless result: {string.Join(',',actual)}.");
                Console.WriteLine("PASS: verified route sends without MES session, uses event operator and holds missing operator.");
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--verified-recovery"))
            {
                VerifiedRouteRecoveryWorker Reviewer() => new(provider.GetRequiredService<IServiceScopeFactory>(),
                    TimeProvider.System, NullLogger<VerifiedRouteRecoveryWorker>.Instance);
                using var reviewer = Reviewer();
                await Scenario("RESUME", 20, 20, ["BALANCING"], 7);
                var firstSends = fake.sends.Count;
                fake.moUnavailable = true;
                await Next();
                fake.moUnavailable = false;
                fake.replaceStation = true;
                // One real historical rejection plus edge cases, all predating the next successful trial.
                var resumeIds = await db.Database.SqlQueryRaw<long>("""
                    SELECT result_id AS "Value" FROM mes_delivery WHERE wo='RESUME' ORDER BY result_id
                    """).ToArrayAsync();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE mes_delivery SET state=mes_delivery_state_code('NEEDS_REVIEW'),
                        detail='No active catalog group with a usable station on STF_08 for ACTIVE_BALANCE, part P.',
                        next_retry_at=NULL,updated_at=now()
                    WHERE wo='RESUME' AND result_id<>{resumeIds[6]};
                    """);
                var beforeHistory = fake.testDataReads;
                if (await reviewer.RunOnceAsync(default) != 0 || fake.testDataReads != beforeHistory)
                    throw new Exception("Locked unverified route must not trigger recovery.");
                await AdvanceHour();
                await Next();
                if (fake.sends.Count != firstSends+2 || fake.sends[^1] != "RESUME-6/BALANCING/NEW-STATION/PASS")
                    throw new Exception($"Missing verified station: {string.Join(',',fake.sends.Skip(firstSends))}, {string.Join(',',await OrderStates("RESUME"))}");
                // Add the synthetic rejected-200 case only now. Before verification such an
                // attempt intentionally prevents an automatic station change for the entire route.
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO mes_wo_attempt(result_id,route_id,state,http_status,response)
                    SELECT d.result_id,a.route_id,a.state,CASE WHEN d.result_id={resumeIds[2]} THEN 200 ELSE a.http_status END,
                        CASE WHEN d.result_id={resumeIds[2]} THEN 'OK' ELSE a.response END
                    FROM mes_delivery d CROSS JOIN mes_wo_attempt a
                    WHERE a.result_id={resumeIds[0]} AND d.result_id=ANY({new[] {resumeIds[1],resumeIds[2],resumeIds[3],resumeIds[5]}});
                    INSERT INTO mes_failure_visibility(result_id,hidden_by) VALUES({resumeIds[3]},'test');
                    UPDATE production_result_events SET "LineName"='STF_21' WHERE "Id"={resumeIds[5]};
                    """);
                var afterVerify = fake.yieldReads;
                using var timedOutReview = Reviewer();
                fake.scenarioWo = "HISTORY-TIMEOUT";
                try
                {
                    await timedOutReview.RunOnceAsync(default);
                    throw new Exception("An incomplete history request should defer recovery.");
                }
                catch (ModelProfileException ex) when (ex.StatusCode == 504) { }
                finally { fake.scenarioWo = "RESUME"; }
                var afterTimeout = fake.testDataReads;
                if (await timedOutReview.RunOnceAsync(default) != 0 || fake.testDataReads != afterTimeout ||
                    (await OrderStates("RESUME"))[0] != "NEEDS_REVIEW")
                    throw new Exception("History timeout must keep the failure on hold and respect the cooldown.");
                using var restartedReview = Reviewer();
                using var competingReview = Reviewer();
                var changes = await Task.WhenAll(restartedReview.RunOnceAsync(default), competingReview.RunOnceAsync(default));
                if (changes.Sum() != 1 || fake.sends.Count != firstSends+2 ||
                    !(await OrderStates("RESUME")).SequenceEqual(["QUEUED","NEEDS_REVIEW","NEEDS_REVIEW",
                        "NEEDS_REVIEW","NEEDS_REVIEW","NEEDS_REVIEW","SENT"]))
                    throw new Exception("Recovery must skip recorded, acknowledged, hidden, untouched and different-line pieces.");
                if (await reviewer.RunOnceAsync(default) != 0 ||
                    !await db.Database.SqlQuery<bool>($"""
                        SELECT destination->>'Station'='NEW-STATION' AS "Value" FROM mes_delivery WHERE result_id={resumeIds[0]}
                        """).SingleAsync())
                    throw new Exception("Repeated scan changed an already recovered piece or used the stale station.");
                await Next();
                if (fake.sends.Count != firstSends+3 || fake.sends[^1] != "RESUME-0/BALANCING/NEW-STATION/PASS" ||
                    fake.yieldReads != afterVerify || (await OrderStates("RESUME"))[0] != "SENT" || await Next())
                    throw new Exception("Recovered serial must use the verified route exactly once.");
                Console.WriteLine("PASS: verified route recovers only an explicitly rejected serial after restart, no replay under concurrency.");
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--check-resilience"))
            {
                await CheckCircuitAsync();
                await Scenario("STOP-BEFORE", 2, 2, ["ROTOR1"], 1);
                var beforeStop = fake.sends.Count;
                using (var stop = new CancellationTokenSource())
                {
                    fake.stopOnYield = stop;
                    await (Task<bool>)deliver.Invoke(worker, [now.AddMinutes(5),stop.Token,true])!;
                    fake.stopOnYield = null;
                }
                if (fake.sends.Count != beforeStop || !(await OrderStates("STOP-BEFORE")).All(x => x is "QUEUED" or "WAITING_PROFILE"))
                    throw new Exception("Interruption before any send should not mark the piece unknown.");
                await db.Database.ExecuteSqlRawAsync("UPDATE mes_delivery SET next_retry_at=now() WHERE wo='STOP-BEFORE'");
                await Next();
                if (fake.sends.Count != beforeStop+1 || !(await OrderStates("STOP-BEFORE")).SequenceEqual(["SENT"]))
                    throw new Exception("Unsent piece must resume once after interruption.");
                Console.WriteLine("PASS: interrupted preflight resumes without losing or duplicating the serial.");
                await Scenario("SLOW-UNLOCK", 2, 2, ["ROTOR1"], 2, historyFailure: true);
                var startSends = fake.sends.Count;
                fake.moUnavailable = true;
                await Next();
                fake.moUnavailable = false;
                await AdvanceHour();
                await Next();
                var counts = await MesDeliveryHealth.ReadAsync(db, DateTimeOffset.UtcNow, default);
                if (counts.WaitingYield != 1 || counts.WaitingUnlock != 1 || counts.NotOpen != 0 || !await Next(true) ||
                    fake.sends.Count != startSends + 2 ||
                    await db.Database.SqlQueryRaw<bool>("""SELECT EXISTS(SELECT FROM mes_delivery_locks) AS "Value" """).SingleAsync())
                    throw new Exception("The original unlock probe must verify without a second hourly POST.");
                await Next();
                if (!(await OrderStates("SLOW-UNLOCK")).SequenceEqual(["SENT","SENT"]))
                    throw new Exception("Delayed probe did not unblock queued pieces.");
                Console.WriteLine("PASS: delayed unlock yield verified in preparation pass. No duplicate POST.");

                await Scenario("DEEP", 72, 72, ["ROTOR1"], 72);
                await Scenario("OTHER", 2, 2, ["ROTOR1"], 1);
                await using (var held = await db.Database.BeginTransactionAsync())
                {
                    await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtextextended('mes-delivery:DEEP:ACTIVE_BALANCE',0))");
                    if (!await Next() || !(await OrderStates("OTHER")).SequenceEqual(["SENT"]))
                        throw new Exception("Busy order hid another WO behind the first 64 rows.");
                    await held.CommitAsync();
                }
                fake.scenarioWo = "DEEP"; fake.scenarioTarget = 72; fake.scenarioRecorded.Clear();
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var drain = typeof(MesDeliveryWorker).GetMethod("DrainAsync",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var beforeLoad = fake.sends.Count;
                var beforeReads = fake.yieldReads;
                for (var batch = 0; batch < 12 && fake.sends.Count < beforeLoad + 72; batch++)
                    await (Task<int>)drain.Invoke(worker, [now.AddMinutes(15),false,CancellationToken.None])!;
                var elapsed = timer.ElapsedMilliseconds;
                if ((await OrderStates("DEEP")).Count(s => s == "SENT") != 72 ||
                    fake.sends.Count != beforeLoad + 72 || fake.sends.Skip(beforeLoad).Distinct().Count() != 72 ||
                    fake.yieldReads != beforeReads + 2)
                    throw new Exception($"Backlog failed. Sent {fake.sends.Count-beforeLoad}, yield reads {fake.yieldReads-beforeReads}.");
                if (await db.Database.SqlQueryRaw<bool>("""
                    SELECT EXISTS(
                      SELECT FROM mes_usage_count c FULL JOIN
                        (SELECT wo,process,part,group_name,count(*) qty FROM
                           (SELECT DISTINCT * FROM mes_usage_source WHERE part IS NOT NULL) s GROUP BY 1,2,3,4) ref
                        USING(wo,process,part,group_name) WHERE coalesce(c.qty,0)<>coalesce(ref.qty,0)
                    ) AS "Value"
                    """).SingleAsync())
                    throw new Exception("Transactional counters diverged from the distinct MES results.");
                Console.WriteLine($"PASS: locked head fairness, 72 serials in {elapsed} ms with fake MES, two yield reads, counters reconciled.");

                await db.Database.ExecuteSqlRawAsync("UPDATE mes_delivery SET updated_at=now()-interval '20 minutes' WHERE wo='DEEP'");
                async Task VerifyAudit(string expected)
                {
                    var factory = provider.GetRequiredService<IServiceScopeFactory>();
                    using var audit = new MesYieldAuditWorker(factory,
                        new MesTraffic(Microsoft.Extensions.Options.Options.Create(new RotorMonitor.Api.Options.JobControlOptions()),TimeProvider.System),
                        new SystemJobMonitor(factory, TimeProvider.System, NullLogger<SystemJobMonitor>.Instance),
                        TimeProvider.System, NullLogger<MesYieldAuditWorker>.Instance);
                    await db.Database.ExecuteSqlRawAsync("DELETE FROM system_job_status WHERE job_name='mes-yield-audit'");
                    await audit.StartAsync(default);
                    try
                    {
                        for (var n=0; n<100; n++)
                        {
                            var status = await db.Database.SqlQueryRaw<string>("""
                                SELECT status AS "Value" FROM system_job_status WHERE job_name='mes-yield-audit'
                                """).SingleOrDefaultAsync();
                            if (status == expected && fake.sends.Count == beforeLoad + 72) return;
                            await Task.Delay(100);
                        }
                        throw new Exception("Yield audit failed or resent a serial: " + expected);
                    }
                    finally { await audit.StopAsync(default); }
                }
                await VerifyAudit("HEALTHY");
                fake.scenarioRecorded.Clear();
                await VerifyAudit("DEGRADED");
                Console.WriteLine("PASS: yield audit detects absent group without sending another serial.");
                await Scenario("UNCERTAIN", 2, 2, ["ROTOR1"], 1);
                fake.timeoutOnSend = true;
                await Next();
                fake.timeoutOnSend = false;
                if (!(await OrderStates("UNCERTAIN")).SequenceEqual(["UNVERIFIED"]))
                    throw new Exception("Timeout was not held for review.");
                if (Directory.Exists(receipts))
                    throw new Exception("Database dispatch must not create any receipt directory.");
                var guarded = await db.Database.SqlQueryRaw<int>("""
                    SELECT count(*)::int AS "Value" FROM mes_wo_attempt a
                    JOIN mes_delivery d USING(result_id)
                    WHERE d.wo='DEEP' AND d.state=8 AND a.dispatch_position=1
                    AND a.state=mes_attempt_state_code('ACCEPTED')
                    """).SingleAsync();
                if (guarded != 72) throw new Exception($"Expected 72 durable dispatch claims, got {guarded}.");
                if (await db.Database.SqlQueryRaw<bool>("""SELECT EXISTS(SELECT FROM mes_receipt_cleanup) AS "Value" """).SingleAsync())
                    throw new Exception("Retired cleanup queue is still receiving records.");
                Console.WriteLine("PASS: 72 committed PostgreSQL dispatch claims, no receipt files or cleanup backlog.");
                // Reuse the isolated timeout fixture as a fresh, unsent reservation.
                // No HTTP client is involved in the claim race.
                var claim = typeof(ModelProfileService).Assembly.GetType("RotorMonitor.Api.MES.Services.MesDispatchGuard")!
                    .GetMethod("ClaimAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                var row = await db.Database.SqlQueryRaw<long[]>("""
                    SELECT ARRAY[a.result_id,a.id,a.route_id] AS "Value" FROM mes_wo_attempt a
                    JOIN mes_delivery d USING(result_id) WHERE d.wo='UNCERTAIN'
                    """).SingleAsync();
                async Task<bool> TryClaim()
                {
                    await using var other = provider.CreateAsyncScope();
                    var ctx = other.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
                    try
                    {
                        await (Task)claim.Invoke(null, [ctx,row[0],row[1],row[2],1,CancellationToken.None])!;
                        return true;
                    }
                    catch (InvalidOperationException ex) when (ex.Message.StartsWith("MES dispatch was already claimed")) { return false; }
                }
                if (await TryClaim()) throw new Exception("An uncertain POST was replayable.");
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE mes_delivery SET state=mes_delivery_state_code('SENDING') WHERE result_id={row[0]};
                    UPDATE mes_wo_attempt SET state=mes_attempt_state_code('RESERVED'),dispatch_position=0 WHERE id={row[1]};
                    """);
                var wins = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => TryClaim()));
                if (wins.Count(won => won) != 1 || await TryClaim())
                    throw new Exception("Duplicate dispatch admission.");
                Console.WriteLine("PASS: 8 concurrent PostgreSQL claims, one winner, replay refused.");
                var migration = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions
                    .GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db);
                const string previousSchema = "20261218090000_PlanningScheduleFlag";
                await migration.MigrateAsync(previousSchema);
                var script = migration.GenerateScript(previousSchema,"20261218160000_MesFlowHealth",
                    Microsoft.EntityFrameworkCore.Migrations.MigrationsSqlGenerationOptions.Idempotent);
                await using var sql = new NpgsqlConnection(settings.ConnectionString);
                await sql.OpenAsync();
                for (var passNo = 0; passNo < 2; passNo++)
                    await using (var command = new NpgsqlCommand(script,sql)) await command.ExecuteNonQueryAsync();
                if (await db.Database.SqlQueryRaw<long>("""SELECT qty AS "Value" FROM mes_usage_count WHERE wo='DEEP' AND group_name='' """).SingleAsync() != 72)
                    throw new Exception("Idempotent deployment did not backfill all existing deliveries.");
                Console.WriteLine("PASS: deployment script applied twice on populated database, counts preserved.");
                return;
            }

            if (Environment.GetCommandLineArgs().Contains("--route-recovery"))
            {
                var manualRepair = new RouteRecoveryService(db, profiles);
                await Scenario("FIX-OLD", 10, 10, ["ROTOR1"], 1);
                fake.moUnavailable = true;
                await Next();
                fake.moUnavailable = false;
                fake.replaceStation = true;
                var lockedId = await db.Database.SqlQueryRaw<long>("""SELECT result_id AS "Value" FROM mes_delivery WHERE wo='FIX-OLD' """).SingleAsync();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE mes_delivery SET state=mes_delivery_state_code('NEEDS_REVIEW'),
                        detail='No active catalog group with a usable station on STF_08 for ACTIVE_BALANCE, part P.',
                        updated_at=now(),next_retry_at=NULL WHERE result_id={lockedId}
                    """);
                var lockedInfo = JsonSerializer.SerializeToElement(await manualRepair.PreviewAsync(lockedId, default));
                var lockedRequest = new RouteRecoveryService.Request(lockedInfo.GetProperty("UpdatedAt").GetDateTimeOffset(),
                    new("STF_08","ROTOR","ROTOR1","NEW-STATION"), true);
                var manualSends = fake.sends.Count;
                if (lockedInfo.GetProperty("Mode").GetString() != "QUEUE") throw new Exception("Missing queue-only recovery.");
                try { await manualRepair.RunAsync(lockedId, lockedRequest with { QueueOnly = false }, "test", default);
                    throw new Exception("A lock must prohibit immediate manual sends."); }
                catch (ModelProfileException e) when (e.StatusCode == 409) { }
                await manualRepair.RunAsync(lockedId, lockedRequest, "test", default);
                if (await Next() || fake.sends.Count != manualSends || !(await OrderStates("FIX-OLD")).SequenceEqual(["QUEUED"]))
                    throw new Exception("Saving a locked route must not bypass hourly delivery.");
                await AdvanceHour();
                await Next();
                if (!(await OrderStates("FIX-OLD")).SequenceEqual(["SENT"]) || fake.sends.Count != manualSends + 1 ||
                    !fake.sends[^1].Contains("/ROTOR1/NEW-STATION/"))
                    throw new Exception("Hourly delivery did not use the corrected station.");
                fake.replaceStation = false;
                Console.WriteLine("PASS: manual station change for rejected MO respects lock and hourly delivery.");

                await Scenario("FIX-ACK", 10, 10, ["ROTOR1"], 1, "ROTOR1");
                await Next(); await Next(true); await Next(true);
                var ackId = await db.Database.SqlQueryRaw<long>("""SELECT result_id AS "Value" FROM mes_delivery WHERE wo='FIX-ACK' """).SingleAsync();
                var ackInfo = JsonSerializer.SerializeToElement(await manualRepair.PreviewAsync(ackId, default));
                if (ackInfo.GetProperty("Mode").GetString() != "VERIFY") throw new Exception("Unverified must use recheck.");
                var stamp = ackInfo.GetProperty("UpdatedAt").GetDateTimeOffset();
                var visibleCount = (await MesDeliveryHealth.ReadAsync(db,DateTimeOffset.UtcNow,default)).Unverified;
                foreach (var hide in new[] { true, false })
                {
                    if (!await MesDeliveryRecheckService.SetHiddenAsync(db,ackId,stamp,hide,"test",default) ||
                        (await MesDeliveryHealth.ReadAsync(db,DateTimeOffset.UtcNow,default)).Unverified != visibleCount-(hide ? 1 : 0))
                        throw new Exception("Unverified count must follow Hide and Restore.");
                }
                Console.WriteLine("PASS: Unverified count excludes hidden failures and includes restored failures.");
                var ackSends = fake.sends.Count;
                try { await manualRepair.RunAsync(ackId, lockedRequest with { UpdatedAt = stamp }, "test", default);
                    throw new Exception("An unknown attempt must never be requeued manually."); }
                catch (ModelProfileException e) when (e.StatusCode == 409) { }
                await manualRepair.RecheckAsync(ackId, new(stamp), default);
                if (!(await OrderStates("FIX-ACK")).SequenceEqual(["UNVERIFIED"])) throw new Exception("Missing evidence must hold.");
                fake.scenarioRecorded.Add("ROTOR1");
                await manualRepair.RecheckAsync(ackId, new(stamp), default);
                if (!(await OrderStates("FIX-ACK")).SequenceEqual(["SENT"]) || fake.sends.Count != ackSends)
                    throw new Exception("Serial recheck must require yield and exact history without another send.");
                Console.WriteLine("PASS: single serial recheck holds missing evidence, confirms later without replay.");

                await Scenario("FIX-ROUTE", 10, 10, ["ROTOR1"], 4);
                await db.Database.ExecuteSqlRawAsync("""
                    UPDATE mes_delivery SET state=mes_delivery_state_code('NEEDS_REVIEW'),
                        detail='No eligible destination remains in the saved delivery plan.', next_retry_at=NULL
                    WHERE wo='FIX-ROUTE';
                    UPDATE mes_delivery SET next_retry_at=now() WHERE result_id IN
                        (SELECT result_id FROM mes_delivery_read WHERE barcode='FIX-ROUTE-2');
                    UPDATE mes_delivery SET detail='The part delivery quota has been reached.' WHERE result_id IN
                        (SELECT result_id FROM mes_delivery_read WHERE barcode='FIX-ROUTE-3');
                    """);
                var ids = await db.Database.SqlQueryRaw<long>("""SELECT result_id AS "Value" FROM mes_fixable_route WHERE wo='FIX-ROUTE' ORDER BY result_id""").ToArrayAsync();
                if (ids.Length != 2) throw new Exception("Incorrect fix eligibility.");
                static RouteRecoveryService Recovery(AsyncServiceScope s) =>
                    new(s.ServiceProvider.GetRequiredService<RotorMonitorDbContext>(),
                        s.ServiceProvider.GetRequiredService<ModelProfileService>());
                await using var a = provider.CreateAsyncScope();
                await using var b = provider.CreateAsyncScope();
                var primary = Recovery(a);
                var second = Recovery(b);
                var preview = JsonSerializer.SerializeToElement(await primary.PreviewAsync(ids[0], default));
                var input = new RouteRecoveryService.Request(preview.GetProperty("UpdatedAt").GetDateTimeOffset(),
                    new("STF_08", "ROTOR", "ROTOR1", "ROTOR1"));
                var sentBefore = fake.sends.Count;
                async Task<bool> TrySend(RouteRecoveryService service)
                {
                    try { await service.RunAsync(ids[0], input, "test", default); return true; }
                    catch (ModelProfileException ex) when (ex.StatusCode == 409) { Console.WriteLine(ex.Message); return false; }
                }
                var results = await Task.WhenAll(TrySend(primary), TrySend(second));
                if (results.Count(x => x) != 1 || fake.sends.Count != sentBefore + 1 ||
                    !(await OrderStates("FIX-ROUTE")).SequenceEqual(["SENT","QUEUED","NEEDS_REVIEW","NEEDS_REVIEW"]) ||
                    await TrySend(second)) throw new Exception("Concurrent/stale recovery or queue scope failed.");
                Console.WriteLine("PASS: manual route trial, concurrent submission, stale replay and scoped requeue.");
                async Task<(long Id, RouteRecoveryService.Request Input)> PrepareTrial(string order)
                {
                    await Scenario(order, 10, 10, ["ROTOR1","ROTOR2"], 2);
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE mes_delivery SET state=mes_delivery_state_code('NEEDS_REVIEW'),
                            detail='No eligible destination remains in the saved delivery plan.', next_retry_at=NULL
                        WHERE wo={order}
                        """);
                    var id = await db.Database.SqlQuery<long>($"""
                        SELECT min(result_id) AS "Value" FROM mes_fixable_route WHERE wo={order}
                        """).SingleAsync();
                    var info = JsonSerializer.SerializeToElement(await primary.PreviewAsync(id, default));
                    return (id, input with { UpdatedAt = info.GetProperty("UpdatedAt").GetDateTimeOffset() });
                }
                var delayed = await PrepareTrial("FIX-DELAY");
                fake.silentGroup = "ROTOR1";
                await primary.RunAsync(delayed.Id, delayed.Input, "test", default);
                if (!(await OrderStates("FIX-DELAY")).SequenceEqual(["VERIFYING_GROUP","NEEDS_REVIEW"]))
                    throw new Exception("No requeue before yield verification.");
                fake.scenarioRecorded.Add("ROTOR1");
                await Next(true);
                if (!(await OrderStates("FIX-DELAY")).SequenceEqual(["SENT","QUEUED"]) || fake.sends.Count != sentBefore + 2)
                    throw new Exception("Delayed verification must resume without resending.");
                var rejected = await PrepareTrial("FIX-REJECT");
                await primary.RunAsync(rejected.Id, rejected.Input, "test", default);
                var retry = JsonSerializer.SerializeToElement(await primary.PreviewAsync(rejected.Id, default));
                if (retry.GetProperty("draft").GetProperty("Group").GetString() != "ROTOR1" ||
                    retry.GetProperty("Matching").GetInt32() != 2) throw new Exception("Draft or matching reason lost.");
                await primary.RunAsync(rejected.Id, new(retry.GetProperty("UpdatedAt").GetDateTimeOffset(),
                    new("STF_08","ROTOR","ROTOR2","ROTOR2")), "test", default);
                if (!(await OrderStates("FIX-REJECT")).SequenceEqual(["SENT","QUEUED"]))
                    throw new Exception("Corrected trial did not resume the matching queue.");
                var timeout = await PrepareTrial("FIX-TIMEOUT");
                fake.timeoutOnSend = true;
                await primary.RunAsync(timeout.Id, timeout.Input, "test", default);
                if (!(await OrderStates("FIX-TIMEOUT")).SequenceEqual(["UNVERIFIED","NEEDS_REVIEW"]) ||
                    fake.sends.Count != sentBefore + 5)
                    throw new Exception("An uncertain send must not promote a route.");
                Console.WriteLine("PASS: deferred verification, rejected draft, corrected trial and timeout.");
                return;
            }

            await Scenario("FIRST-CHECK", 2, 2, ["ROTOR_BALANCE", "MAIN_ROTOR_FEED", "ROTOR_CASE_FEED", "ROTOR_AOI_GLUE", "ROTOR1"], 2, "ROTOR_BALANCE");
            var before = fake.sends.Count;
            await (Task<bool>)deliver.Invoke(worker, [DateTimeOffset.UtcNow, CancellationToken.None, true])!;
            if (!(await OrderStates("FIRST-CHECK")).SequenceEqual(["VERIFYING_GROUP","QUEUED"]) ||
                fake.sends.Count != before + 1 || !fake.sends[^1].Contains("/ROTOR_BALANCE/"))
                throw new Exception("A delayed profile group must not trigger a second send.");
            fake.scenarioRecorded.Add("ROTOR_BALANCE");
            await Next(true);
            if (!(await OrderStates("FIRST-CHECK")).SequenceEqual(["SENT","QUEUED"]) || fake.sends.Count != before + 1)
                throw new Exception("Delayed history must confirm the original profile route without resending.");
            Console.WriteLine("PASS: delayed profile verification without another send.");

            var boundary = DateTimeOffset.UtcNow;
            if (!await Next(true) || await Next(true) || fake.sends.Count != before + 1)
                throw new Exception("Verified route must leave subsequent pieces queued.");
            if (await (Task<bool>)deliver.Invoke(worker, [boundary.AddHours(-1), CancellationToken.None, false])!)
                throw new Exception("A piece received after the cutoff must wait.");
            if (!await (Task<bool>)deliver.Invoke(worker, [boundary, CancellationToken.None, false])! ||
                fake.sends.Count != before + 2 || await Next())
                throw new Exception("Preparation across the hour must not postpone or duplicate a due piece.");

            const string traceWo = "FIRST-CHECK";
            static JsonElement RouteResponse(IResult result) => JsonSerializer.SerializeToElement(
                ((IValueHttpResult)result).Value, JsonSerializerOptions.Web);
            var list = RouteResponse(await MesRouteEndpoints.ListAsync(db, traceWo, "Verified", 1, default));
            var events = RouteResponse(await MesRouteEndpoints.EventsAsync(db, traceWo, null, null, false, default));
            var history = RouteResponse(await MesRouteEndpoints.EventsAsync(db, traceWo, null, null, true, default));
            var traceTotals = RouteResponse(await MesRouteEndpoints.SummaryAsync(db, traceWo, default));
            if (list.GetProperty("items").GetArrayLength()!=1 || traceTotals[0].GetProperty("sent").GetInt32()!=2 ||
                !history.ToString().Contains("ROUTE_VERIFIED") || !history.ToString().Contains("PROFILE_SAVED") ||
                history.ToString().Contains("TRIAL_RESPONSE") || !events.ToString().Contains("yieldAfter") ||
                events.GetProperty("items").EnumerateArray().Count(e=>e.GetProperty("kind").GetString()=="TRIAL_RESPONSE")!=1)
                throw new Exception($"Invalid route trace: {list} {events} {traceTotals}");
            var planKey = events.GetProperty("plans")[0].GetProperty("id").GetInt64();
            if (RouteResponse(await MesRouteEndpoints.EventsAsync(db, "OTHER-WO", planKey, null, false, default))
                    .GetProperty("items").GetArrayLength() != 0 ||
                traceTotals[0].GetProperty("groups").GetString() != "ROTOR_BALANCE" ||
                traceTotals[0].GetProperty("target").GetInt32() != 2)
                throw new Exception("Trace scope or active route totals incorrect.");
            await using (var traceTx = await db.Database.BeginTransactionAsync())
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE mes_wo_route SET station='CHANGED' WHERE plan_id={planKey}");
                var changedTrace = RouteResponse(await MesRouteEndpoints.EventsAsync(db,traceWo,planKey,null,false,default));
                var olderTrial = changedTrace.GetProperty("items").EnumerateArray().Single(e=>e.GetProperty("kind").GetString()=="TRIAL_RESPONSE");
                if (!changedTrace.ToString().Contains("DESTINATION_CHANGED") || olderTrial.GetProperty("station").GetString()=="CHANGED")
                    throw new Exception("Changed station overwrote historical destination.");
                await traceTx.RollbackAsync();
            }
            Console.WriteLine("PASS: trace, filtered route history, aggregate totals and verified fast path.");
            await Scenario("SINGLE-CAP", 2, 4, ["BALANCING"], 5);
            before = fake.sends.Count;
            for (var round = 0; round < 5; round++) await Next();
            if (!(await OrderStates("SINGLE-CAP")).SequenceEqual(["SENT","SENT","SENT","SENT","NEEDS_REVIEW"]) ||
                fake.sends.Count != before + 4)
                throw new Exception("A single group must stop at the part target even without a Full response.");
            Console.WriteLine("PASS: single BALANCING group continues beyond WO target up to the part target.");
            await db.ModelProfileRoutes.Where(x => x.IsActive && x.PartNoCondition == pass.Production.PartNo)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.IsActive, false));
            await Scenario("DISCOVERY", 2, 2, ["MAIN_ROTOR_FEED", "ROTOR_CASE_FEED", "ROTOR_AOI_GLUE", "ROTOR1"], 1);
            before = fake.sends.Count;
            await Next();
            if (!(await OrderStates("DISCOVERY")).SequenceEqual(["SENT"]) ||
                fake.sends.Count != before + 1 || !fake.sends[^1].Contains("/ROTOR1/"))
                throw new Exception("Discovery must use only active catalog groups.");

            await Scenario("VERIFY-RETRY", 2, 2, ["ROTOR1"], 1, historyFailure: true);
            before = fake.sends.Count;
            await Next();
            if (!(await OrderStates("VERIFY-RETRY")).SequenceEqual(["VERIFYING_GROUP"]))
                throw new Exception("History failure must leave verification pending.");
            await Next(true);
            if (!(await OrderStates("VERIFY-RETRY")).SequenceEqual(["SENT"]) || fake.sends.Count != before + 1)
                throw new Exception("Verification recovery must not resend the piece.");
            Console.WriteLine("PASS: history API failure and verification recovery without resending.");

            await Scenario("MULTI-GROUP", 2, 5, ["ROTOR1", "ROTOR2", "ROTOR3"], 6);
            before = fake.sends.Count;
            for (var round = 0; round < 7; round++) await Task.WhenAll(Next(), Next(), Next());
            var multiStates = await OrderStates("MULTI-GROUP");
            var multiSends = fake.sends.Skip(before).ToArray();
            if (multiStates.Count(x => x == "SENT") != 5 || multiStates.Last() != "NEEDS_REVIEW" ||
                multiSends.Count(x => x.Contains("/ROTOR1/")) != 2 || multiSends.Count(x => x.Contains("/ROTOR2/")) != 2 ||
                multiSends.Count(x => x.Contains("/ROTOR3/")) != 1)
                throw new Exception($"Quota/concurrency failure: {string.Join(',', multiStates)}; {string.Join(',', multiSends)}");
            Console.WriteLine("PASS: parallel workers, per-group caps, 2+2+1 remainder, no over-send and retained WO plans.");

            async Task Side(string order, string side, int count, int offset = 0)
            {
                for (var index = offset; index < offset + count; index++)
                    await ingest.AcceptAsync(pass with { EventId = Guid.NewGuid(), Production = pass.Production with
                        { WorkOrder = order, SerialNumber = $"{order}-{side}-{index}", PartNo = $"PART-{side}", PartName = $"ROTOR ASSY MODEL ({side})" } }, default);
            }
            if (Environment.GetCommandLineArgs().Contains("--discovery-loop"))
            {
                foreach (var g in new[] { "ROTOR_BALANCE1", "ROTOR_BALANCE2", "ROTOR_BALANCE3" })
                    db.MesGroupCatalog.Add(new() { GroupName = g, ProcessType = Process, Status = "ACTIVE", CreatedAt = now, UpdatedAt = now });
                await db.SaveChangesAsync();
                string[] line = ["ROTOR_BALANCE1","ROTOR_BALANCE2","BALANCING","ROTOR_BALANCE3","ROTOR_BALANCE_F","ROTOR_BALANCE_R","PACKING"];
                async Task ReviewDue()
                {
                    using var serviceScope = provider.CreateScope();
                    await new WorkOrderDeliveryPlanService(serviceScope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>(),
                        serviceScope.ServiceProvider.GetRequiredService<ModelProfileService>()).ReviewDueAsync(default);
                }
                async Task<long> Legacy(string order)
                {
                    await Scenario(order, 2496, 2496, ["BALANCING"], 0, "BALANCING");
                    await Side(order, "F", 1);
                    await Next(); await Next(true); await Next(true);
                    if (!(await OrderStates(order)).SequenceEqual(["UNVERIFIED"]))
                        throw new Exception($"Missing legacy hold for {order}: {string.Join(',',await OrderStates(order))}");
                    fake.scenarioGroups = line;
                    return (await db.Database.SqlQuery<long>($"""
                        UPDATE mes_delivery SET detail='MES acknowledged old serial, but yield did not increase after 3 checks. No resend.',
                            next_retry_at=NULL WHERE wo={order} RETURNING result_id AS "Value"
                        """).ToListAsync()).Single();
                }

                before = fake.sends.Count;
                var originalId = await Legacy("OLD-F");
                var previewService = new RouteRecoveryService(db,profiles);
                var preview = JsonSerializer.SerializeToElement(await previewService.PreviewAsync(originalId,default));
                var staleStamp = preview.GetProperty("UpdatedAt").GetDateTimeOffset();
                if (preview.GetProperty("stations").GetArrayLength()!=1 ||
                    preview.GetProperty("stations")[0].GetProperty("Group").GetString()!="ROTOR_BALANCE_F")
                    throw new Exception("Expected only F as the untried destination.");
                await Side("OLD-F","F",1,1);
                await Next();
                await Task.WhenAll(ReviewDue(), ReviewDue());
                await Next(true); await Next(); await ReviewDue();
                if (!fake.sends.Skip(before).SequenceEqual(["OLD-F-F-0/BALANCING/BALANCING/PASS",
                    "OLD-F-F-0/ROTOR_BALANCE_F/ROTOR_BALANCE_F/PASS", "OLD-F-F-1/ROTOR_BALANCE_F/ROTOR_BALANCE_F/PASS"]) ||
                    !(await OrderStates("OLD-F")).SequenceEqual(["SENT","SENT"]))
                    throw new Exception($"Legacy recovery: {string.Join(',',fake.sends.Skip(before))} / {string.Join(',',await OrderStates("OLD-F"))}");
                try { await previewService.RecheckAsync(originalId,new(staleStamp),default); throw new Exception("Stale preview accepted."); }
                catch (ModelProfileException e) when (e.StatusCode==409) { }
                Console.WriteLine("PASS: legacy F ACK resumes once across instances, skips numbered, opposite and packing groups and releases the backlog.");

                before = fake.sends.Count;
                await Scenario("TWIN-NUMBERS",10,10,line,0,"BALANCING");
                await Side("TWIN-NUMBERS","R",1);
                await Next(); await Next(true);
                if (!fake.sends.Skip(before).SequenceEqual(["TWIN-NUMBERS-R-0/BALANCING/BALANCING/PASS",
                    "TWIN-NUMBERS-R-0/ROTOR_BALANCE_R/ROTOR_BALANCE_R/PASS"]) ||
                    !(await OrderStates("TWIN-NUMBERS")).SequenceEqual(["SENT"])) throw new Exception("Incorrect R candidates.");
                Console.WriteLine("PASS: R trial uses only the shared group and R on a line with numbered stages.");

                before = fake.sends.Count;
                await Scenario("TWIN-MANY",10,10,["BALANCING","ROTOR_BALANCE","ROTOR_BALANCE_F","ROTOR_BALANCE_R"],0);
                await Side("TWIN-MANY","F",1);
                await Next(); await Next(true);
                if (fake.sends.Count != before+3 || fake.sends.Skip(before).Distinct().Count()!=3 ||
                    !(await OrderStates("TWIN-MANY")).SequenceEqual(["SENT"]))
                    throw new Exception($"Many destinations: {string.Join(',',fake.sends.Skip(before))} / {string.Join(',',await OrderStates("TWIN-MANY"))}");
                Console.WriteLine("PASS: three distinct destinations, one shared quota, one stable winner.");

                await Legacy("OLD-RECORDED");
                before = fake.sends.Count;
                await ReviewDue();
                if (fake.sends.Count != before || !(await OrderStates("OLD-RECORDED")).SequenceEqual(["UNVERIFIED"]))
                    throw new Exception("Recorded serial must not be sent to a new group.");
                fake.scenarioRecorded.Add("BALANCING");
                await db.Database.ExecuteSqlRawAsync("UPDATE mes_delivery SET next_retry_at=NULL WHERE wo='OLD-RECORDED'");
                await ReviewDue();
                if (fake.sends.Count != before || !(await OrderStates("OLD-RECORDED")).SequenceEqual(["SENT"]))
                    throw new Exception("Delayed original yield must reconcile without POST.");
                Console.WriteLine("PASS: recorded barcode is held, later yield resolves without replay.");

                var oldManualId = await Legacy("OLD-MANUAL");
                var manualPreview = JsonSerializer.SerializeToElement(await previewService.PreviewAsync(oldManualId,default));
                var stamp = manualPreview.GetProperty("UpdatedAt").GetDateTimeOffset();
                before = fake.sends.Count;
                var selection = new RouteRecoveryService.Request(stamp, new("STF_08","ROTOR","ROTOR_BALANCE_F","ROTOR_BALANCE_F"));
                await previewService.RunAsync(oldManualId,selection,"test",default);
                await Next(true);
                try { await previewService.RunAsync(oldManualId,selection,"test",default); throw new Exception("Replayed selection."); }
                catch (ModelProfileException e) when (e.StatusCode==409) { }
                if (fake.sends.Count!=before+1 || !(await OrderStates("OLD-MANUAL")).SequenceEqual(["SENT"]))
                    throw new Exception("Manual selection was not verified exactly once.");
                Console.WriteLine("PASS: explicit untried manual selection is serialized and cannot be replayed.");

                await Scenario("TWIN-EMPTY-DELAY", 10,10,line,0);
                await Side("TWIN-EMPTY-DELAY","F",1);
                await Next(); await Next(true); await Next(true);
                before = fake.sends.Count;
                fake.scenarioRecorded.Add("ROTOR_BALANCE_F");
                await db.Database.ExecuteSqlRawAsync("UPDATE mes_delivery SET next_retry_at=NULL WHERE wo='TWIN-EMPTY-DELAY'");
                await ReviewDue();
                if (fake.sends.Count!=before || !(await OrderStates("TWIN-EMPTY-DELAY")).SequenceEqual(["SENT"]))
                    throw new Exception("Delayed split evidence not applied.");
                Console.WriteLine("PASS: delayed barcode and yield select the second group without sending again.");
                foreach (var testWo in new[] { "RECORDED-SUCCESS", "RECORDED-TIMEOUT", "RECORDED-CONFLICT", "RECORDED-MISSING" })
                {
                    var parentId = await Legacy(testWo);
                    await Side(testWo, "F", 3, 1);
                    await Next(); await Next(); await Next();
                    before = fake.sends.Count;
                    fake.timeoutOnSend = testWo == "RECORDED-TIMEOUT";
                    await Task.WhenAll(ReviewDue(), ReviewDue());
                    fake.timeoutOnSend = false;
                    if (fake.sends.Count != before + 1 || fake.sends[^1] != $"{testWo}-F-0/ROTOR_BALANCE_F/ROTOR_BALANCE_F/PASS")
                        throw new Exception($"Must reuse the original F only: {string.Join(',',fake.sends.Skip(before))} {string.Join(',',await OrderStates(testWo))}");
                    if (testWo == "RECORDED-CONFLICT") fake.scenarioRecorded.Add("BALANCING");
                    await Next(true); await Next(true); await Next(true); await Next(); await Next();
                    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE mes_delivery SET next_retry_at=NULL WHERE wo={testWo} AND state=mes_delivery_state_code('UNVERIFIED')");
                    await ReviewDue(); await Next(); await Next();
                    var all = await OrderStates(testWo);
                    var count = testWo == "RECORDED-SUCCESS" ? 4 : 1;
                    if (fake.sends.Count != before+count || all[0]!=(count==4 ? "SENT" : "UNVERIFIED") ||
                        (count==4 ? all.Skip(1).Any(s=>s!="SENT") : all.Skip(1).Any(s=>s!="WAITING_PROFILE")))
                        throw new Exception($"Gate failed {testWo}: {string.Join(',',all)} / {string.Join(',',fake.sends.Skip(before))}");
                    if (testWo=="RECORDED-CONFLICT")
                    {
                        var rechecked = await new MesDeliveryRecheckService(db,profiles).RunAsync(default,testWo);
                        if (rechecked.Confirmed != 0 || fake.sends.Count != before+1)
                            throw new Exception("Recheck must not override conflicting group yields.");
                    }
                    if (testWo=="RECORDED-MISSING")
                    {
                        fake.scenarioRecorded.Add("ROTOR_BALANCE_F");
                        await new MesDeliveryRecheckService(db,profiles).RunAsync(default,testWo);
                        if ((await OrderStates(testWo))[0]!="SENT" || fake.sends.Count!=before+1)
                            throw new Exception("Late yield must reconcile the same serial without replay.");
                    }
                    if (count == 4)
                    {
                        if ((await MesDeliveryRecheckService.PendingOrdersAsync(db,default)).Contains(testWo) ||
                            (await MesFailureBroadcastWorker.ReadAsync(db,default)).Ids.Contains(parentId.ToString()))
                            throw new Exception("Recovered serial still counted as a failure.");
                    }
                    Console.WriteLine($"PASS: {testWo} reuses only the original serial across groups, release depends on yield.");
                }


                return;
            }
            if (Environment.GetCommandLineArgs().Contains("--group-discovery"))
            {
                await Scenario("PROFILE-SEED", 3, 3, ["ROTOR1"], 1);
                await Next();
                var seedProfileId = await db.ModelProfiles.AsNoTracking().Where(x => x.ModelName == Model)
                    .Select(x => x.Id).SingleAsync();
                var infoBefore = fake.lineInfoReads;
                var yieldBefore = fake.yieldReads;
                await Scenario("PROFILE-HIT", 3, 3, ["BALANCING"], 2);
                fake.scenarioRecorded.Add("ROTOR1");
                before = fake.sends.Count;
                await Task.WhenAll(Next(true), Next(true));
                await Next();
                if (!(await OrderStates("PROFILE-HIT")).SequenceEqual(["SENT","SENT"]) ||
                    fake.lineInfoReads != infoBefore || fake.yieldReads != yieldBefore + 2 ||
                    !fake.sends.Skip(before).SequenceEqual(["PROFILE-HIT-0/ROTOR1/ROTOR1/PASS","PROFILE-HIT-1/ROTOR1/ROTOR1/PASS"]))
                    throw new Exception($"Profile hit must skip line info, verify once and use the stored station. {fake.lineInfoReads-infoBefore} line, {fake.yieldReads-yieldBefore} yield.");
                Console.WriteLine("PASS: exact confirmed profile and WO yield skip line info, including concurrent preparation.");

                await Scenario("PROFILE-MISS", 3, 3, ["ROTOR1","BALANCING","PACKING"], 2, "ROTOR1");
                fake.scenarioRecorded.Add("ROTOR1");
                before = fake.sends.Count;
                await Next(); await Next(true);
                if (fake.sends.Count != before+1 || fake.lineInfoReads != infoBefore)
                    throw new Exception("Delayed profile yield must be polled before discovery.");
                await Task.WhenAll(Next(true), Next(true));
                await Next(true); await Next();
                if (!(await OrderStates("PROFILE-MISS")).SequenceEqual(["SENT","SENT"]) ||
                    fake.lineInfoReads != infoBefore + 1 ||
                    !fake.sends.Skip(before).SequenceEqual(["PROFILE-MISS-0/ROTOR1/ROTOR1/PASS",
                        "PROFILE-MISS-0/BALANCING/BALANCING/PASS","PROFILE-MISS-1/BALANCING/BALANCING/PASS"]))
                    throw new Exception($"Profile fallback failed: {string.Join(',', await OrderStates("PROFILE-MISS"))} {string.Join(',', fake.sends.Skip(before))}");
                var updated = await db.ModelProfiles.AsNoTracking().Include(x => x.Routes).SingleAsync(x => x.Id == seedProfileId);
                if (updated.SourceWorkOrder != "PROFILE-MISS" || !updated.Routes.Any(x => x.GroupName == "BALANCING" && x.IsActive) ||
                    updated.Routes.Any(x => x.GroupName == "ROTOR1" && x.IsActive))
                    throw new Exception("Only a verified winner should replace the stale route on the existing profile.");
                Console.WriteLine("PASS: discovery after stale profile compares both baselines and updates the original profile.");

                await Scenario("PROFILE-CONFLICT", 3, 3, ["BALANCING","ROTOR1"], 1);
                fake.scenarioRecorded.Add("ROTOR1");
                await Next();
                if (fake.lineInfoReads != infoBefore + 2 || fake.sends[^1] != "PROFILE-CONFLICT-0/ROTOR1/ROTOR1/PASS")
                    throw new Exception("A conflict with the old profile must discover the actual line route.");
                Console.WriteLine("PASS: conflicting profile uses line info.");
                await Scenario("PROFILE-FULL", 4, 4, ["ROTOR2","ROTOR1"], 3);
                fake.scenarioRecorded.Add("ROTOR1");
                before = fake.sends.Count;
                await Next(); await Next(); await Next();
                if (!(await OrderStates("PROFILE-FULL")).SequenceEqual(["SENT","SENT","SENT"]) ||
                    !fake.sends.Skip(before).SequenceEqual(["PROFILE-FULL-0/ROTOR1/ROTOR1/PASS",
                    "PROFILE-FULL-1/ROTOR1/ROTOR1/PASS","PROFILE-FULL-1/ROTOR2/ROTOR2/PASS","PROFILE-FULL-2/ROTOR2/ROTOR2/PASS"]))
                    throw new Exception("Profile route reaching Full must discover the next numbered group.");
                Console.WriteLine("PASS: full profile destination rolls over to next stage for the same serial.");

                await Scenario("PROFILE-STATION", 3, 3, ["ROTOR2"], 2);
                fake.scenarioRecorded.Add("ROTOR2");
                before = fake.sends.Count;
                await Next(); await Next();
                if (!(await OrderStates("PROFILE-STATION")).SequenceEqual(["SENT","SENT"]) ||
                    !fake.sends.Skip(before).SequenceEqual(["PROFILE-STATION-0/ROTOR2/ROTOR2/PASS",
                    "PROFILE-STATION-0/ROTOR2/NEW-STATION/PASS","PROFILE-STATION-1/ROTOR2/NEW-STATION/PASS"]))
                    throw new Exception($"Refresh stale station after explicit rejection: {string.Join(',',fake.sends.Skip(before))} {string.Join(',',await OrderStates("PROFILE-STATION"))}");
                Console.WriteLine("PASS: stale profile station corrected on explicit rejection.");
                string[] groups = ["ROTOR_BALANCE_F","PACKING","BALANCING","ROTOR_BALANCE_R","BALANCING"];
                foreach (var side in new[] { "R", "F" })
                foreach (var mode in new[] { "SHARED", "SPLIT", "BOTH", "EMPTY", "LATE" })
                {
                    var name = $"TWIN-{mode}-{side}";
                    var split = "ROTOR_BALANCE_" + side;
                    await Scenario(name, 4, 4, groups, 0, mode == "SPLIT" ? "BALANCING" : mode == "BOTH" ? null : split);
                    await Side(name, side, 1);
                    before = fake.sends.Count;
                    await Task.WhenAll(Next(true), Next(true), Next(true));
                    var sent = fake.sends.Skip(before).ToArray();
                    if (!sent.SequenceEqual(new[] { $"{name}-{side}-0/BALANCING/BALANCING/PASS", $"{name}-{side}-0/{split}/{split}/PASS" }))
                        throw new Exception($"Unexpected trial sequence for {name}: {string.Join(',', sent)}");
                    if (mode == "LATE") fake.scenarioRecorded.Add(split);
                    await Next(true); await Next(true);
                    var success = mode is "SHARED" or "SPLIT";
                    var expected = success ? "SENT" : "UNVERIFIED";
                    var states = await OrderStates(name);
                    if (!states.SequenceEqual([expected]) || fake.sends.Count != before + 2)
                        throw new Exception($"Invalid twin trial {name}: {string.Join(',',states)}.");
                    var winners = await db.Database.SqlQuery<string>($"""
                        SELECT r.group_name AS "Value" FROM mes_wo_route r JOIN mes_wo_plan p ON p.id=r.plan_id
                        JOIN work_orders w ON w."Id"=p.work_order_id WHERE w."WorkOrderNumber"={name} AND r.verified
                        """).ToArrayAsync();
                    if (!winners.SequenceEqual(success ? new[] { mode == "SHARED" ? "BALANCING" : split } : Array.Empty<string>()))
                        throw new Exception($"Incorrect saved route for {name}.");
                    var quota = await db.Database.SqlQuery<int>($"""
                        SELECT count(*)::int AS "Value" FROM rotor_quota_piece WHERE wo={name} AND state='accepted'
                        """).SingleAsync();
                    if (quota != (mode == "SHARED" ? 1 : 0)) throw new Exception($"Incorrect shared quota for {name}.");
                    if (success)
                    {
                        var opposite = side == "R" ? "F" : "R";
                        await Side(name, opposite, 1);
                        await Next();
                        var expectedGroup = mode == "SHARED" ? "BALANCING" : "ROTOR_BALANCE_" + opposite;
                        if (fake.sends.Count != before + 3 || !fake.sends[^1].Contains("/" + expectedGroup + "/") ||
                            !(await OrderStates(name)).SequenceEqual(["SENT","SENT"]))
                            throw new Exception($"Incorrect opposite part after {name}.");
                    }
                    Console.WriteLine($"PASS: {name} concurrent discovery and quota.");
                }
                // A definitive full response transfers this piece, not just future pieces.
                await Scenario("GROUP-FULL", 3, 6, ["ROTOR2","ROTOR1"], 2);
                before = fake.sends.Count;
                await Next(); await Next();
                if (!fake.sends.Skip(before).SequenceEqual(["GROUP-FULL-0/ROTOR1/ROTOR1/PASS",
                    "GROUP-FULL-0/ROTOR2/ROTOR2/PASS","GROUP-FULL-1/ROTOR2/ROTOR2/PASS"]) ||
                    !(await OrderStates("GROUP-FULL")).SequenceEqual(["SENT","SENT"]))
                    throw new Exception("Single parts must switch sequentially on a definitive full reply.");
                Console.WriteLine("PASS: single part ROTOR1 full switches to ROTOR2.");
                await Scenario("TWIN-RESTART", 4, 4, groups, 0);
                await Side("TWIN-RESTART", "R", 1);
                before = fake.sends.Count;
                await Next(true);
                // Restore the crash window before the exception handler persisted its outcome.
                var restored = await db.Database.ExecuteSqlRawAsync("""
                    UPDATE mes_delivery d SET state=mes_delivery_state_code('SENDING'),next_retry_at=NULL,
                        updated_at=now()-interval '1 minute'
                    WHERE wo='TWIN-RESTART' AND EXISTS(SELECT FROM mes_wo_attempt a
                        WHERE a.result_id=d.result_id AND a.state=mes_attempt_state_code('RESERVED')
                        AND a.response LIKE 'TwinDiscoveryV1:%')
                    """);
                using var restarted = new MesDeliveryWorker(provider.GetRequiredService<IServiceScopeFactory>(),
                    Microsoft.Extensions.Options.Options.Create(new RotorMonitor.Api.Options.JobControlOptions()),
                    new SystemJobMonitor(provider.GetRequiredService<IServiceScopeFactory>(),TimeProvider.System,
                        NullLogger<SystemJobMonitor>.Instance), NullLogger<MesDeliveryWorker>.Instance);
                await (Task<bool>)deliver.Invoke(restarted,[now.AddMinutes(5), CancellationToken.None, true])!;
                if (restored != 1 || !(await OrderStates("TWIN-RESTART")).SequenceEqual(["UNVERIFIED"]) ||
                    fake.sends.Count != before + 1)
                    throw new Exception("Restart must not replay a partially transmitted twin discovery.");
                Console.WriteLine("PASS: fresh worker holds a partial trial without replaying the serial.");
                await Scenario("TWIN-INTERRUPT", 4, 4, groups, 0);
                await Side("TWIN-INTERRUPT","R",1);
                before = fake.sends.Count;
                await Next(true);
                if (!(await OrderStates("TWIN-INTERRUPT")).SequenceEqual(["UNVERIFIED"]) || fake.sends.Count != before + 2)
                    throw new Exception("Second request timeout must not promote the first group.");
                await Side("TWIN-INTERRUPT","F",1);
                await Task.WhenAll(Next(), Next());
                if (fake.sends.Count != before + 2 || !(await OrderStates("TWIN-INTERRUPT")).SequenceEqual(["UNVERIFIED","WAITING_PROFILE"]))
                    throw new Exception("An uncertain twin trial must protect both sides.");
                Console.WriteLine("PASS: interrupted discovery holds both sides without resending.");
                return;
            }
            await Scenario("TWIN-SPLIT", 2, 2, ["ROTOR_BALANCE_F", "ROTOR_BALANCE_R"], 0);
            var profileId = await db.ModelProfiles.AsNoTracking().Select(x => x.Id).SingleAsync();
            foreach (var side in new[] { "F", "R" })
                db.ModelProfileRoutes.Add(new() { ModelProfileId = profileId, GroupName = "ROTOR_BALANCE", LineName = "STF_08",
                    SectionName = "ROTOR", StationName = "OLD", PartNoCondition = $"PART-{side}", PartNameCondition = $"ROTOR ASSY MODEL ({side})" });
            await db.SaveChangesAsync();
            await Side("TWIN-SPLIT", "F", 1); await Side("TWIN-SPLIT", "R", 1);
            before = fake.sends.Count;
            await Next(); await Next();
            if (!(await OrderStates("TWIN-SPLIT")).All(x => x == "SENT") ||
                !fake.sends.Skip(before).Any(x => x.Contains("-F-0/ROTOR_BALANCE_F/")) ||
                !fake.sends.Skip(before).Any(x => x.Contains("-R-0/ROTOR_BALANCE_R/")))
                throw new Exception("Twin split routes must replace a saved shared route using the part side.");
            Console.WriteLine("PASS: old shared Twin profile automatically replaced by separate F/R destinations.");

            await Scenario("TWIN-SHARED", 4, 4, ["ROTOR_BALANCE"], 0);
            await Side("TWIN-SHARED", "F", 3); await Side("TWIN-SHARED", "R", 2);
            before = fake.sends.Count;
            for (var index = 0; index < 5; index++) await Next();
            var shared = await OrderStates("TWIN-SHARED");
            if (shared.Count(x => x == "SENT") != 4 || shared.Count(x => x == "NEEDS_REVIEW") != 1 || fake.sends.Skip(before).Count(x => x.Contains("/ROTOR_BALANCE/")) != 4)
            {
                var quota = await db.Database.SqlQuery<string>($"""
                    SELECT side||':'||state||':'||barcode AS "Value" FROM rotor_quota_piece WHERE wo={"TWIN-SHARED"} ORDER BY side,barcode
                    """).ToArrayAsync();
                throw new Exception($"Shared Twin must send only half per side: {string.Join(',', shared)} Quota={string.Join(',', quota)}");
            }
            Console.WriteLine("PASS: shared Twin verified starting history, half per side and no excess send.");

            await Scenario("TWIN-BALANCING", 4, 4, ["BALANCING"], 0);
            await Side("TWIN-BALANCING", "F", 1);
            await Side("TWIN-BALANCING", "R", 1);
            before = fake.sends.Count;
            await Next(); await Next();
            if (!(await OrderStates("TWIN-BALANCING")).SequenceEqual(["SENT", "SENT"]) ||
                fake.sends.Skip(before).Count(x => x.Contains("/BALANCING/")) != 2)
                throw new Exception("Both rotor sides must be able to use the line's shared BALANCING group.");

            await Scenario("TIMEOUT", 2, 2, ["ROTOR1"], 2);
            fake.timeoutOnSend = true;
            before = fake.sends.Count;
            await Next(); await Next();
            if (!(await OrderStates("TIMEOUT")).SequenceEqual(["UNVERIFIED", "WAITING_PROFILE"]) || fake.sends.Count != before + 1)
                throw new Exception("Timeout must not resend or allow more pieces before first-group verification.");
            Console.WriteLine("PASS: timeout blocks resending and subsequent pieces until verification.");

            var timedOutId = await db.ProductionResultEvents.AsNoTracking().Where(x => x.SerialNumber == "TIMEOUT-0").Select(x => x.Id).SingleAsync();
            if (await WorkOrderDeliveryPlanService.QueueRetryAsync(db, timedOutId, default))
                throw new Exception("An uncertain timeout must not be requeued by the ordinary retry endpoint.");
            // Keep the unresolved WO out of subsequent test rounds.
            await db.Database.ExecuteSqlRawAsync("UPDATE mes_delivery SET state=mes_delivery_state_code('NEEDS_REVIEW') WHERE wo='TIMEOUT' AND state=mes_delivery_state_code('WAITING_PROFILE')");
            fake.timeoutOnSend = false;
            await Scenario("MISSING-RETRY", 2, 2, ["ROTOR1"], 1, "ROTOR1");
            before = fake.sends.Count;
            await Next();
            var retryId = await db.ProductionResultEvents.AsNoTracking().Where(x => x.SerialNumber == "MISSING-RETRY-0").Select(x => x.Id).SingleAsync();
            var missingStates = await OrderStates("MISSING-RETRY");
            if (!missingStates.SequenceEqual(["VERIFYING_GROUP"]) ||
                await WorkOrderDeliveryPlanService.QueueRetryAsync(db, retryId, default))
                throw new Exception("Pending history cannot be requeued for another send.");
            fake.scenarioRecorded.Add("ROTOR1");
            await Next();
            if (!(await OrderStates("MISSING-RETRY")).SequenceEqual(["SENT"]) || fake.sends.Count != before + 1)
                throw new Exception("History recovery must preserve a single send.");

            await Scenario("UNCONFIRMED", 2, 2, ["ROTOR1", "ROTOR2"], 1, "ROTOR1");
            before = fake.sends.Count;
            await Next();
            await Next(true);
            await Next(true);
            if (!(await OrderStates("UNCONFIRMED")).SequenceEqual(["UNVERIFIED"]) || fake.sends.Count != before + 1)
                throw new Exception("Repeated empty yield reads must stop without sending an acknowledged piece again.");
            Console.WriteLine("PASS: bounded verification preserves the reservation without another send.");

            var reads = fake.testDataReads;
            await Scenario("BARCODE-CHECK", 2, 2, ["ROTOR1"], 1, "ROTOR1");
            before = fake.sends.Count;
            await Next();
            await Next(true);
            await Next(true);
            if (!(await OrderStates("BARCODE-CHECK")).SequenceEqual(["UNVERIFIED"]) || fake.sends.Count != before + 1 || fake.testDataReads != reads)
                throw new Exception("Missing yield must never fall back to test data or resend.");
            Console.WriteLine("PASS: barcode history cannot substitute for missing yield.");

            const string retryWo = "RECOMMENDATION-RETRY";
            await Scenario(retryWo, 2, 2, ["ROTOR1"], 2);
            fake.recommendationMissing = true;
            before = fake.sends.Count;
            await Next(); await Next();
            if (!(await OrderStates(retryWo)).SequenceEqual(["WAITING_PROFILE", "WAITING_PROFILE"]) ||
                await Next() || fake.sends.Count != before)
                throw new Exception("Missing recommendations must schedule a retry without sending or polling again immediately.");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_delivery SET next_retry_at=now() - interval '1 second' WHERE wo={retryWo};
                UPDATE mes_delivery SET state=mes_delivery_state_code('NEEDS_REVIEW'),next_retry_at=NULL
                WHERE result_id IN (SELECT result_id FROM mes_delivery_read WHERE wo={retryWo} AND barcode={retryWo + "-1"});
                """);
            fake.recommendationMissing = false;
            await Next(); await Next();
            if (!(await OrderStates(retryWo)).SequenceEqual(["SENT", "SENT"]) || fake.sends.Count != before + 2)
                throw new Exception("Both scheduled retries and legacy recommendation misses must recover automatically.");
            Console.WriteLine("PASS: recommendation backoff and automatic recovery of new and legacy deliveries.");

            foreach (var detailTargetWo in new[] { "DETAIL-TARGET", "DETAIL-TARGET-INVALID" })
            {
                await Scenario(detailTargetWo, 2, 2, ["ROTOR1"], 1);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO work_order_part_targets(work_order_id,part_no,plan_qty,first_result_at,resolved_at,lookup_status)
                    SELECT "Id",{pass.Production.PartNo},2,now(),now(),2::smallint FROM work_orders WHERE "WorkOrderNumber"={detailTargetWo}
                    ON CONFLICT (work_order_id,part_no) DO UPDATE SET plan_qty=2,resolved_at=now(),lookup_status=2
                    """);
                fake.recommendationQuantityInvalid = detailTargetWo == "DETAIL-TARGET-INVALID";
                fake.recommendationMissing = !fake.recommendationQuantityInvalid;
                if (fake.recommendationQuantityInvalid)
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE mes_delivery SET state=mes_delivery_state_code('NEEDS_REVIEW'),
                            detail={$"MES did not return one usable requiredQty for part {pass.Production.PartNo} on WO {detailTargetWo}."}
                        WHERE wo={detailTargetWo}
                        """);
                before = fake.sends.Count;
                await Next();
                if (!(await OrderStates(detailTargetWo)).SequenceEqual(["SENT"]) || fake.sends.Count != before + 1)
                    throw new Exception("A verified WO detail target must allow delivery when the recommendation quantity is unavailable.");
            }
            fake.recommendationMissing = false;
            fake.recommendationQuantityInvalid = false;
            Console.WriteLine("PASS: verified WO detail target fills in for a missing recommendation or unusable quantity.");

            var extensionTest = Environment.GetCommandLineArgs().Contains("--check-extensions");
            if (extensionTest)
            {
                // Stop history is intentionally incompatible with the downgrade test in the standard suite.
                foreach (var (order, response) in new[] { ("SINGLE-FULL", "Work order Full"), ("SINGLE-TARGET", "Target Reached (Full)") })
                {
                    await Scenario(order, 2, 6, ["ROTOR1"], 5);
                    before = fake.sends.Count;
                    await Next(); await Next(); await Next();
                    fake.fullResponse = response;
                    await Next();
                    fake.fullResponse = null;
                    await Next();
                    var states = await OrderStates(order);
                    if (!states.SequenceEqual(["SENT", "SENT", "SENT", "MES_FULL", "MES_FULL"]) ||
                        fake.sends.Count != before + 4 || fake.sends.Skip(before).Any(x => !x.Contains("/ROTOR1/")))
                        throw new Exception($"Single group stop failure: {string.Join(',', states)}");
                }
                const string unavailableWo = "MO-UNAVAILABLE";
                await Scenario(unavailableWo, 2, 2, ["ROTOR1"], 2);
                var beforeClosed = fake.sends.Count;
                fake.moUnavailable = true;
                await Next(); await Next();
                fake.moUnavailable = false;
                if (fake.sends.Count != beforeClosed+1 || !await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS (SELECT FROM mes_delivery_locks WHERE wo={unavailableWo}
                        AND retry_count=1 AND next_retry_at=mes_next_hour(locked_at)
                        AND last_response ILIKE '%MO IS NOT INLINE OR CLOSED%') AS "Value"
                    """).SingleAsync())
                    throw new Exception("Unavailable MO must pause the queue until the next hour.");
                await AdvanceHour();
                await Next(); await Next();
                if (fake.sends.Count != beforeClosed+3 || !(await OrderStates(unavailableWo)).SequenceEqual(["SENT","SENT"]))
                    throw new Exception("The MO probe and remaining piece must both complete.");
                Console.WriteLine("PASS: Unavailable MO retries hourly and resumes the queue.");
                await Scenario("MO-FULL", 2, 2, ["ROTOR1"], 2);
                var beforeFull = fake.sends.Count;
                fake.moFull = true;
                await Next(); await Next();
                fake.moFull = false;
                if (fake.sends.Count != beforeFull+1 || !(await OrderStates("MO-FULL")).SequenceEqual(["MES_FULL","MES_FULL"]))
                    throw new Exception("A full group must not receive further sends.");
                Console.WriteLine("PASS: Full routes stop after one response.");
                var initialReads = fake.yieldReads;
                await Scenario("VERIFY-ONCE", 3, 3, ["ROTOR1"], 3);
                await Next();
                var verifiedSends = fake.sends.Count;
                var verifiedReads = fake.yieldReads;
                var lineReads = fake.lineInfoReads;
                fake.scenarioRecorded.Clear();
                fake.scenarioRecorded.Add("BALANCING");
                await Next(); await Next();
                if (!(await OrderStates("VERIFY-ONCE")).SequenceEqual(["SENT","SENT","SENT"]) ||
                    verifiedReads < initialReads + 2 || fake.yieldReads != verifiedReads || fake.lineInfoReads != lineReads ||
                    fake.sends.Count != verifiedSends + 2 || fake.sends.Skip(verifiedSends).Any(x => !x.Contains("/ROTOR1/")))
                    throw new Exception("Only the first piece should verify the WO route. Later sends must use the saved group.");
                Console.WriteLine("PASS: verified route skips yield and line info for subsequent pieces.");

                await Scenario("REVERIFY", 4, 4, ["ROTOR1"], 4);
                await Next();
                var beforeError = fake.yieldReads;
                fake.fullResponse = "Invalid group";
                await Next();
                fake.fullResponse = null;
                if (beforeError < verifiedReads + 2 || fake.yieldReads != beforeError)
                    throw new Exception("A new WO needs its own verification even with a model profile.");
                await Next();
                var afterRecovery = fake.yieldReads;
                await Next();
                if (!(await OrderStates("REVERIFY")).SequenceEqual(["SENT","NEEDS_REVIEW","SENT","SENT"]) ||
                    afterRecovery < beforeError + 2 || fake.yieldReads != afterRecovery)
                    throw new Exception("After a rejection the next piece must verify again before the route is reused.");
                Console.WriteLine("PASS: MES rejection requires fresh verification once.");
            }
            await Scenario("MANUAL", 2, 2, ["ROTOR1"], 1);
            var manualId = await db.ProductionResultEvents.AsNoTracking().Where(x => x.SerialNumber == "MANUAL-0").Select(x => x.Id).SingleAsync();
            before = fake.sends.Count;
            var manual = JsonSerializer.SerializeToElement(await profiles.SendManualAsync(manualId, [new("STF_08", "ROTOR", "ROTOR1", "ROTOR1")], default));
            if (manual.GetProperty("state").GetString() != "SENT" || fake.sends.Count != before + 1)
                throw new Exception("Manual delivery must use the same verified plan and quota.");
            var readsBeforeRecovery = fake.yieldReads;
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE mes_delivery SET state=mes_delivery_state_code('SENDING') WHERE result_id={manualId}");
            await Next();
            if (!(await OrderStates("MANUAL")).SequenceEqual(["SENT"]) || fake.sends.Count != before + 1 || fake.yieldReads != readsBeforeRecovery)
                throw new Exception("Recovery of a durable accepted attempt must never resend.");
            Console.WriteLine("PASS: manual delivery uses the same verification rules; accepted-attempt recovery does not resend.");

            const string limitWo = "PART-LIMIT";
            db.WorkOrders.Add(new() { WorkOrderNumber = limitWo, Model = Model, TargetQty = 10, CreatedAt = now, UpdatedAt = now });
            await db.SaveChangesAsync();
            ProductionResultRequest LimitPiece(string serial, string part = "LIMIT-F") => pass with
            {
                EventId = Guid.NewGuid(),
                Production = pass.Production with { WorkOrder = limitWo, SerialNumber = serial, PartNo = part }
            };
            var first = await ingest.AcceptAsync(LimitPiece("LIMIT-1"), default);
            if (first.PassQty != 1 || first.TargetQty != null) throw new Exception("First result must be accepted with a pending target.");
            var dashboardContext = new DefaultHttpContext();
            dashboardContext.User = new(new System.Security.Claims.ClaimsIdentity([], "test"));
            dashboardContext.Request.Headers.Authorization = "Bearer dashboard-test";
            using var targetCache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
            var dashboard = new DashboardQueryService(db, targetCache, TimeProvider.System,
                Microsoft.Extensions.Options.Options.Create(new RotorMonitor.Api.Options.TimeOptions()), fake,
                new HttpContextAccessor { HttpContext = dashboardContext }, scopes: provider.GetRequiredService<IServiceScopeFactory>());
            var recent = JsonSerializer.SerializeToElement(await dashboard.GetOverviewAsync(default), jsonWeb)
                .GetProperty("recentActivity").EnumerateArray().ToArray();
            if (recent.Length == 0 || recent.Any(item => !item.TryGetProperty("mesStatus", out var status)
                || string.IsNullOrEmpty(status.GetString()) || item.GetProperty("mesDeliveryId").GetInt64() <= 0))
                throw new Exception("Overview must include delivery status and history ID for each recent result.");
            await dashboard.GetOverviewAsync(default);
            // A global overview resolves at most eight due WOs per pass. Fetch this card
            // explicitly so the concurrency test always starts with a confirmed target.
            await dashboard.GetMachinesAsync(new MachineDashboardQueryParameters { ProcessType=Process, Search=limitWo }, default);
            if (fake.targetDetailCalls!=1) throw new Exception("Missing confirmed target before simultaneous submissions.");
            async Task<(ProductionResultRequest Request, ProductionResultAcceptedResponse? Accepted)> Submit(ProductionResultRequest piece)
            {
                await using var pieceScope = provider.CreateAsyncScope();
                try { return (piece, await ingestion(pieceScope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>()).AcceptAsync(piece, default)); }
                catch (PartTargetFullException ex) when (ex.PassQty == 2 && ex.TargetQty == 2) { return (piece, null); }
            }
            var simultaneous = await Task.WhenAll(Submit(LimitPiece("LIMIT-2")), Submit(LimitPiece("LIMIT-3") with
            {
                Machine = pass.Machine with { MacAddress = "02-11-22-33-44-56" }
            }));
            var winner = simultaneous.Single(x => x.Accepted != null);
            var duplicate = await ingest.AcceptAsync(winner.Request, default);
            var cards = JsonSerializer.SerializeToElement(await dashboard.GetMachinesAsync(
                new MachineDashboardQueryParameters { ProcessType = Process, Search = "PART-LIMIT" }, default),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var jobs = cards.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("currentJob")).ToArray();
            if (jobs.Length == 0 || jobs.Any(x => x.GetProperty("targetQty").GetInt32() != 2 || x.GetProperty("actualQty").GetInt32() != 2))
                throw new Exception("Machine cards must read the same persisted target and PASS count.");
            var otherPart = await ingest.AcceptAsync(LimitPiece("LIMIT-R-1", "LIMIT-R"), default);
            if (winner.Accepted!.Code != "PART_TARGET_REACHED" || winner.Accepted.PassQty != 2 ||
                !duplicate.Duplicate || duplicate.Code != winner.Accepted.Code || duplicate.TargetQty != 2 ||
                !otherPart.Accepted || otherPart.PassQty != 1 || fake.targetDetailCalls != 1)
                throw new Exception("Part target lookup, concurrency, duplicate receipt or independent part failed.");
            Console.WriteLine("PASS: pending first result, token-only planQty lookup once, concurrent last piece, duplicate receipt and independent parts.");

            if (extensionTest)
            {
                async Task<int?> Extend(ExtensionRequest input,string? admin=null)
                {
                    await using var approvalScope = provider.CreateAsyncScope();
                    var approval = await ProductionExtensionService.ApproveAsync(input,admin,
                        approvalScope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>(),default);
                    return ((IStatusCodeHttpResult)approval).StatusCode;
                }
                for (var n=2;n<=4;n++) await ingest.AcceptAsync(LimitPiece("LIMIT-R-"+n,"LIMIT-R"),default);
                if (!await db.WorkOrderProcessSummaries.AnyAsync(s=>s.WorkOrderRecord!.WorkOrderNumber==limitWo && s.Status=="COMPLETED"))
                    throw new Exception("Expected the original process to be completed.");
                var proposal = new ExtensionRequest(limitWo,Process,"LIMIT-F",1,MacAddress:"02:11:22:33:44:55");
                var compact = proposal with { MacAddress="021122334455" };
                if (JsonSerializer.SerializeToElement(proposal,jsonWeb).TryGetProperty("machineId",out _) ||
                    await Extend(proposal with { MacAddress="MC-9999" }) != 400 ||
                    await Extend(proposal with { MacAddress="invalid" }) != 400 ||
                    await Extend(proposal with { MacAddress="020000000099" }) != 409 ||
                    await Extend(proposal with { MacAddress=null }) != 400)
                    throw new Exception("Extensions must require a valid MAC with matching production history.");
                var approvals = await Task.WhenAll(Enumerable.Range(0,8).Select(i=>Extend(i%2==0?proposal:compact)));
                if (approvals.Count(x=>x==200)!=1 || approvals.Count(x=>x==409)!=7)
                    throw new Exception("Only one concurrent extension may succeed: "+string.Join(",",approvals));
                if (!await db.WorkOrderProcessSummaries.AnyAsync(s=>s.WorkOrderRecord!.WorkOrderNumber==limitWo &&
                    s.Status=="ACTIVE" && s.PurgeAfter==null && s.CompletedAt==null))
                    throw new Exception("Extension failed to cancel retention.");
                var adminRequest = proposal with { RequestId=Guid.NewGuid(),Reason="replacement" };
                if (await Extend(adminRequest,"admin")!=409) throw new Exception("Unused extension was bypassed.");
                var extraPiece=LimitPiece("EXTRA-1");
                var acceptedExtra=await ingest.AcceptAsync(extraPiece,default);
                if (acceptedExtra.TargetQty!=3 || acceptedExtra.PassQty!=3 ||
                    !await db.ProductionResultEvents.AnyAsync(e=>e.EventId==extraPiece.EventId && e.ExtensionNo==1) ||
                    await Extend(proposal)!=409 || await Extend(adminRequest,"admin")!=200)
                    throw new Exception("Extended production limit or authorization failed.");
                var secondExtra=await ingest.AcceptAsync(LimitPiece("EXTRA-2"),default);
                if (secondExtra.TargetQty!=4 || secondExtra.PassQty!=4 || await Extend(adminRequest,"admin")!=409)
                    throw new Exception("Repeated admin request changed the allocation.");
                if (!await db.WorkOrderProcessSummaries.AnyAsync(s=>s.WorkOrderRecord!.WorkOrderNumber==limitWo &&
                    s.Status=="COMPLETED" && s.PurgeAfter==null))
                    throw new Exception("Reopened scope did not close and wait for MES.");
                Console.WriteLine("PASS: 8 machine requests, one approval, enforced admin allocation, original SN table and idempotency.");
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO machine_app_settings(id,settings,revision,updated_at,updated_by)
                    VALUES (1,jsonb_build_object('Admin_PERMISSION',jsonb_build_array('test-approver'),'Role_PERMISSION',jsonb_build_array()),1,now(),'test')
                    """);
                async Task<int?> ApproveWithLogin(ExtensionRequest input)
                {
                    var response = await ProductionExtensionService.ApproveByLoginIdAsync(input, db, default);
                    return ((IStatusCodeHttpResult)response).StatusCode;
                }
                var byLogin = adminRequest with { LoginID="test-approver", RequestId=Guid.NewGuid() };
                if (await ApproveWithLogin(byLogin with { LoginID=null })!=400 ||
                    await ApproveWithLogin(byLogin with { LoginID="not-permitted" })!=403 ||
                    await ApproveWithLogin(byLogin with { MacAddress=null })!=400 ||
                    await ApproveWithLogin(byLogin with { MacAddress="020000000099" })!=409 ||
                    await ApproveWithLogin(byLogin)!=200 || await ApproveWithLogin(byLogin)!=409)
                    throw new Exception("Login ID approval failed permission, machine history or retry checks.");
                Console.WriteLine("PASS: tokenless admin extension, login permission, machine history and duplicate checks.");
                return;
            }
            await Scenario("TWIN-HISTORY", 4, 4, ["ROTOR_BALANCE"], 0);
            await Side("TWIN-HISTORY", "F", 1);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO part_catalogs(part_no,part_name,source,updated_at)
                VALUES ('PART-F','ROTOR ASSY MODEL (F)','WO_DETAIL',now())
                ON CONFLICT(part_no) DO UPDATE SET part_name=EXCLUDED.part_name,source='WO_DETAIL';
                INSERT INTO work_order_part_targets(work_order_id,part_no,plan_qty,first_result_at,resolved_at,lookup_status)
                SELECT "Id",'PART-F',4,now(),now(),2 FROM work_orders WHERE "WorkOrderNumber"='TWIN-HISTORY'
                ON CONFLICT(work_order_id,part_no) DO UPDATE SET lookup_status=2, plan_qty=4,resolved_at=now();
                """);
            var mismatch = pass with { EventId = Guid.NewGuid(), Production = pass.Production with
                { WorkOrder = "TWIN-HISTORY", SerialNumber = "OLDER-F", PartNo = "PART-F", PartName = "ROTOR ASSY MODEL (R)" } };
            var receipt = await ingest.AcceptAsync(mismatch, default);
            var replay = await ingest.AcceptAsync(mismatch, default);
            if (!receipt.Accepted || receipt.Warnings is not [{ Code: "PART_NAME_MISMATCH", MesPartName: "ROTOR ASSY MODEL (F)" }] ||
                !replay.Duplicate || replay.Warnings is not [{ Code: "PART_NAME_MISMATCH" }] ||
                (await db.ProductionResultEvents.AsNoTracking().SingleAsync(x => x.EventId == mismatch.EventId)).PartName != mismatch.Production.PartName)
                throw new Exception("Expected part warning, idempotent replay and original machine evidence.");
            Console.WriteLine("PASS: part mismatch warning, original machine evidence and duplicate response.");
            var rotorHistory = JsonSerializer.SerializeToElement(await profiles.ReadRotorHistoryAsync("TWIN-HISTORY", default));
            if (rotorHistory.GetProperty("front").GetArrayLength() != 1 ||
                rotorHistory.GetProperty("front")[0].GetString() != "OLDER-F" ||
                rotorHistory.GetProperty("unresolved").GetArrayLength() != 1 ||
                rotorHistory.GetProperty("unresolved")[0].GetString() != "UNMATCHED")
                throw new Exception("Shared history must use verified part evidence and preserve ambiguous rows.");
            Console.WriteLine("PASS: shared history by part and unresolved barcode preservation.");


            var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions
                .GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(db);
            await migrator.MigrateAsync("20261205110000_AddWorkOrderPartTargets");
            await migrator.MigrateAsync();
            var migratedDuplicate = await ingest.AcceptAsync(winner.Request, default);
            var retainedPlans = await db.Database.SqlQuery<long>(
                $"""SELECT count(*) AS "Value" FROM mes_wo_plan WHERE work_order_id IS NOT NULL AND process IN (1,2)""").SingleAsync();
            if (migratedDuplicate != duplicate || retainedPlans == 0)
                throw new Exception("Schema consolidation lost delivery plans or accepted result data.");
            Console.WriteLine("PASS: populated schema migration preserves delivery plans and duplicate-result replies.");
            var linkedProfiles = await db.Database.SqlQueryRaw<long>("""
                SELECT count(*) AS "Value" FROM model_profiles p JOIN work_orders w ON w."Id"=p.source_work_order_id
                WHERE p."SourceWorkOrder" IS NULL AND p."Status"=3
                """).SingleAsync();
            var linkedRoutes = await db.Database.SqlQueryRaw<long>("""
                SELECT count(*) AS "Value" FROM model_profile_routes r
                JOIN mes_group_catalog c ON c."Id"=r.mes_group_id WHERE r."GroupName" IS NULL
                """).SingleAsync();
            var linkedRevisions = await db.Database.SqlQueryRaw<long>("""
                SELECT count(*) AS "Value" FROM mes_profile_revision r
                JOIN work_orders w ON w."Id"=r.work_order_id WHERE jsonb_typeof(r.after_json)='object'
                """).SingleAsync();
            if (linkedProfiles == 0 || linkedRoutes == 0 || linkedRevisions == 0)
                throw new Exception("Profile and revision migrations must preserve catalog and source work order links.");
            Console.WriteLine("PASS: profile, catalog and revision foreign keys survive a populated migration.");

            var machineRefId = await db.Machines.Select(x => x.Id).FirstAsync();
            var orderRefId = await db.WorkOrders.Where(x => x.WorkOrderNumber == limitWo).Select(x => x.Id).SingleAsync();
            var archivedResult = new ProductionResultEvent
            {
                EventId = Guid.NewGuid(), MachineRefId = machineRefId, WorkOrderRefId = orderRefId,
                ProcessType = Process, SerialNumber = "ARCHIVE-IDENTITY", PartNo = "ARCHIVE-PART",
                AttemptNo = 1, Result = "PASS", ResultAt = now, ReceivedAt = now, Shift = "UNASSIGNED"
            };
            db.ProductionResultEvents.Add(archivedResult);
            await db.SaveChangesAsync();
            const string archiveDestination = """{"Group":"ROTOR1","Station":"ST01","Line":"STF_08"}""";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO mes_delivery(result_id,wo,process,result,state,received_at,destination)
                VALUES ({archivedResult.Id},{limitWo},1,1,mes_delivery_state_code('SENT'),{now},
                    {archiveDestination}::jsonb)
                """);
            await db.ProductionResultEvents.Where(x => x.Id == archivedResult.Id).ExecuteDeleteAsync();
            var identity = await db.Database.SqlQuery<string>($"""
                SELECT barcode || '/' || part || '/' || state AS "Value" FROM mes_delivery_read
                WHERE result_id={archivedResult.Id}
                """).SingleAsync();
            if (identity != "ARCHIVE-IDENTITY/ARCHIVE-PART/SENT")
                throw new Exception("Delivery history must preserve barcode, part and state after deleting the source result.");
            Console.WriteLine("PASS: history preserves delivery identity after source retention.");

            await profiles.UpdateGroupCatalogAsync("ROTOR_BALANCE", new(Process, "ACTIVE", "ROTOR_BALANCE_RENAMED"), "TEST", default);
            var renamePreserved = await db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS(SELECT 1 FROM model_profile_routes r JOIN mes_group_catalog c ON c."Id"=r.mes_group_id
                        WHERE r."GroupName" IS NULL AND c."GroupName"='ROTOR_BALANCE_RENAMED')
                    AND EXISTS(SELECT 1 FROM mes_wo_route r JOIN mes_group_catalog c ON c."Id"=r.mes_group_id
                        WHERE r.group_name='ROTOR_BALANCE' AND c."GroupName"='ROTOR_BALANCE_RENAMED') AS "Value"
                """).SingleAsync();
            if (!renamePreserved) throw new Exception("Catalog rename must update profiles without rewriting issued WO routes.");
            await profiles.SetStatusAsync(profileId, "INACTIVE", "TEST", default);
            var editedInactive = await profiles.UpdateAsync(profileId, new(Model, "Edited inactive", Process, null, []), "TEST", default);
            if (editedInactive.IsActive || editedInactive.Status != "INACTIVE")
                throw new Exception("Editing a disabled profile must not reactivate it.");
            Console.WriteLine("PASS: catalog rename preserves issued WO routes and inactive profile edits remain inactive.");

            await Scenario("RECHECK", 20, 20, ["ROTOR1"], 12);
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE mes_delivery SET state=mes_delivery_state_code('NEEDS_REVIEW') WHERE wo='RECHECK';
                UPDATE mes_delivery SET state=mes_delivery_state_code('UNVERIFIED') WHERE wo='BARCODE-CHECK';
                UPDATE mes_wo_attempt SET state=mes_attempt_state_code('REJECTED')
                WHERE result_id IN (SELECT result_id FROM mes_delivery WHERE wo='BARCODE-CHECK');
                WITH extra AS (
                    INSERT INTO mes_wo_route(plan_id,group_name,section,station,ordinal,rejected)
                    SELECT r.plan_id,'ROTOR2','ROTOR','ROTOR2',10,true FROM mes_wo_route r
                    JOIN mes_wo_attempt a ON a.route_id=r.id JOIN mes_delivery d ON d.result_id=a.result_id
                    WHERE d.wo='BARCODE-CHECK' RETURNING id
                )
                INSERT INTO mes_wo_attempt(result_id,route_id,state,http_status)
                SELECT d.result_id,extra.id,mes_attempt_state_code('REJECTED'),200
                FROM mes_delivery d CROSS JOIN extra WHERE d.wo='BARCODE-CHECK';
                """);
            fake.scenarioWo = "BARCODE-CHECK";
            fake.scenarioRecorded.Clear();
            before = fake.sends.Count;
            var checker = new MesDeliveryRecheckService(db, profiles);
            var pendingOrders = await MesDeliveryRecheckService.PendingOrdersAsync(db, default);
            if (pendingOrders.Count(order => order == "RECHECK") != 1)
                throw new Exception("Recheck must list each pending WO once across all pages.");
            var failures = await db.Database.SqlQueryRaw<long>("SELECT result_id AS \"Value\" FROM mes_delivery WHERE wo='RECHECK'").ToArrayAsync();
            async Task Toggle(long id, bool hidden)
            {
                var stamp = await db.Database.SqlQuery<DateTimeOffset>($"SELECT updated_at AS \"Value\" FROM mes_delivery WHERE result_id={id}").SingleAsync();
                if (!await MesDeliveryRecheckService.SetHiddenAsync(db, id, stamp, hidden, hidden ? "alice" : "bob", default))
                    throw new Exception("Failed to change shared MES visibility.");
            }
            foreach (var id in failures) await Toggle(id, true);
            if ((await MesDeliveryRecheckService.PendingOrdersAsync(db, default)).Contains("RECHECK") ||
                (await checker.RunAsync(default, "RECHECK")).Total != 0)
                throw new Exception("Hidden orders must be excluded before reading MES history.");
            foreach (var id in failures.Skip(1)) await Toggle(id, false);
            var visibleOnly = await checker.RunAsync(default, "RECHECK");
            if (visibleOnly.Total != 11 || visibleOnly.Queued != 11 ||
                (await OrderStates("RECHECK")).Count(x => x == "NEEDS_REVIEW") != 1)
                throw new Exception("A hidden item must remain untouched while siblings are checked.");
            await Toggle(failures[0], false);
            Console.WriteLine("PASS: shared Hide and Restore across users and partial WO recheck.");
            var singleOrder = await checker.RunAsync(default, "RECHECK");
            if (singleOrder.Total != 1 || singleOrder.Queued != 1 ||
                !(await OrderStates("BARCODE-CHECK")).SequenceEqual(["UNVERIFIED"]))
                throw new Exception("A scoped recheck must only process the selected WO.");
            var summary = await checker.RunAsync(default);
            if (summary.Confirmed != 0 || !(await OrderStates("BARCODE-CHECK")).SequenceEqual(["UNVERIFIED"]) ||
                (await OrderStates("RECHECK")).Count(x => x == "QUEUED") != 12 ||
                !(await OrderStates("TIMEOUT")).Contains("UNVERIFIED") || fake.sends.Count != before)
                throw new Exception($"Recheck must reconcile all pages and preserve uncertain attempts: {summary}");
            var repeated = await checker.RunAsync(default);
            if (repeated.Confirmed != 0 || repeated.Queued != 0 || fake.sends.Count != before)
                throw new Exception("A repeated recheck must not duplicate deliveries.");
            Console.WriteLine("PASS: recheck across pages, barcode confirmation, timeout protection and idempotency.");

            await ingest.AcceptAsync(pass with { EventId = Guid.NewGuid(), Production = pass.Production with
                { WorkOrder = "BARCODE-CHECK", SerialNumber = "BARCODE-CHECK-PEER" } }, default);
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE mes_delivery SET state=mes_delivery_state_code('SENT'),
                    destination=jsonb_build_object('Group','ROTOR1','Station','ROTOR1','Line','STF_08')
                    WHERE result_id IN (SELECT result_id FROM mes_delivery_read WHERE barcode='BARCODE-CHECK-PEER');
                UPDATE mes_delivery SET state=mes_delivery_state_code('NEEDS_REVIEW')
                    WHERE result_id IN (SELECT result_id FROM mes_delivery_read WHERE barcode='BARCODE-CHECK-0');
                UPDATE mes_wo_route r SET station='ROTOR105',verified=false,rejected=true
                    FROM mes_wo_attempt a JOIN mes_delivery_read d ON d.result_id=a.result_id
                    WHERE a.route_id=r.id AND d.barcode='BARCODE-CHECK-0' AND r.group_name='ROTOR1';
                UPDATE mes_wo_attempt SET state=mes_attempt_state_code('REJECTED')
                    WHERE result_id IN (SELECT result_id FROM mes_delivery_read WHERE barcode='BARCODE-CHECK-0');
                """);
            fake.scenarioWo = "BARCODE-CHECK";
            fake.scenarioRecorded.Add("ROTOR1");
            if ((await checker.RunAsync(default, "BARCODE-CHECK")).Confirmed != 1 || fake.sends.Count != before)
                throw new Exception("Corroborated MES group station must resolve an acknowledged legacy send.");

            await Scenario("HISTORY-ONLY", 5, 5, ["ROTOR1"], 3);
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE mes_delivery SET state=mes_delivery_state_code('QUEUED'),
                    destination=jsonb_build_object('Group','ROTOR2','Station','ROTOR2','Line','STF_08','Section','ROTOR'),
                    detail='Destination prepared. The first send for this WO/group will be checked against MES history.'
                    WHERE wo='HISTORY-ONLY';
                UPDATE mes_delivery SET state=mes_delivery_state_code('SENDING'), detail=NULL WHERE wo='HISTORY-ONLY';
                UPDATE mes_delivery SET state=mes_delivery_state_code('NEEDS_REVIEW'),
                    detail='No eligible destination remains in the saved delivery plan.' WHERE wo='HISTORY-ONLY';
                """);
            fake.scenarioWo = "HISTORY-ERROR";
            var apiError = (await checker.RunAsync(default, "HISTORY-ONLY")).Errors.Single();
            if (!apiError.Contains("HTTP 502") || !apiError.Contains("History server unavailable") || apiError.Contains("DO_NOT_DISPLAY"))
                throw new Exception("Expected safe history API status and message.");
            fake.scenarioWo = "HISTORY-TIMEOUT";
            if ((await checker.RunAsync(default, "HISTORY-ONLY")).Skipped != 3)
                throw new Exception("Timeout should preserve all records.");
            await db.Database.ExecuteSqlRawAsync("UPDATE mes_delivery SET next_retry_at=now() WHERE wo='HISTORY-ONLY' AND next_retry_at IS NOT NULL");
            fake.scenarioWo = "HISTORY-ONLY";
            await checker.RetryDueAsync(default);
            if (!(await OrderStates("HISTORY-ONLY")).SequenceEqual(["SENT","NEEDS_REVIEW","NEEDS_REVIEW"]) ||
                fake.sends.Count != before)
                throw new Exception("Only matching MES evidence should reconcile without sending.");
            Console.WriteLine("PASS: history-only confirmation after timeout.");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE mes_delivery SET state=mes_delivery_state_code('NEEDS_REVIEW'),next_retry_at=NULL,
                    detail='Shared Twin history contains barcodes with an unknown F/R side. Verify the starting history before sending.'
                WHERE result_id=(SELECT "Id" FROM production_result_events WHERE "EventId"={mismatch.EventId})
                """);
            await checker.ScheduleTwinChecksAsync(default);
            fake.scenarioWo = "TWIN-HISTORY";
            await checker.RetryDueAsync(default);
            if (await checker.ScheduleTwinChecksAsync(default) != 0 || fake.sends.Count != before)
                throw new Exception("Twin recheck must not repeatedly queue or send a barcode.");
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE mes_delivery SET state=mes_delivery_state_code('NEEDS_REVIEW'),destination=NULL,
                    detail='Shared Twin history contains barcodes with an unknown F/R side.'
                WHERE result_id IN (SELECT result_id FROM mes_delivery_read WHERE barcode='TWIN-HISTORY-F-0')
                """);
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE mes_delivery SET state=mes_delivery_state_code('QUEUED'), detail='History checked. Waiting for hourly delivery.'
                    WHERE result_id IN (SELECT result_id FROM mes_delivery_read WHERE barcode='TWIN-HISTORY-F-0');
                UPDATE mes_delivery SET state=mes_delivery_state_code('SENDING'), detail=NULL
                    WHERE result_id IN (SELECT result_id FROM mes_delivery_read WHERE barcode='TWIN-HISTORY-F-0');
                UPDATE mes_delivery SET state=mes_delivery_state_code('UNVERIFIED'),
                    detail='Delivery was interrupted. Check the recorded attempt before retrying.'
                    WHERE result_id IN (SELECT result_id FROM mes_delivery_read WHERE barcode='TWIN-HISTORY-F-0');
                """);
            if (await checker.ScheduleTwinChecksAsync(default) != 1)
                throw new Exception("Recover only interrupted Twin preparation without send intent.");
            // Unknown historical sides contribute to the baseline. Only contradictory
            // F/R evidence blocks requeue, so exercise that case explicitly.
            fake.scenarioWo = "TWIN-CONFLICT";
            var blocked = await checker.RunAsync(default, "TWIN-HISTORY");
            if (blocked.Queued != 0 || !blocked.Reasons.Any(x => x.Contains("CONFLICT-1")) || fake.sends.Count != before)
                throw new Exception("Shared Twin recheck must report the blocker and not requeue or resend.");
            fake.scenarioWo = "HISTORY-ERROR";
            var unavailable = await checker.RunAsync(default, "TWIN-HISTORY");
            if (!unavailable.Errors.Any(x => x.Contains("HTTP 502")))
                throw new Exception("The API failure must be visible during a Twin recheck.");
            await db.Database.ExecuteSqlRawAsync("""
                UPDATE mes_delivery SET next_retry_at=now() WHERE wo='TWIN-HISTORY' AND next_retry_at IS NOT NULL
                """);
            fake.scenarioWo = "HISTORY-RECOVERED";
            await checker.RetryDueAsync(default);
            if (!await db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS(SELECT FROM mes_delivery_read WHERE barcode='TWIN-HISTORY-F-0' AND state='QUEUED') AS "Value"
                """).SingleAsync() || fake.sends.Count != before)
                throw new Exception("When the blocker clears, automatic recheck should queue without posting.");
            Console.WriteLine("PASS: shared Twin preflight, safe API errors and automatic recovery.");
            const string sourceNumber = "REFERENCE-SOURCE";
            var referenceProfile = new ModelProfile { ModelName = "REFERENCE-PROFILE", SourceWorkOrder = sourceNumber };
            db.ModelProfiles.Add(referenceProfile);
            await db.SaveChangesAsync();
            var sourceOrder = new WorkOrder
            {
                WorkOrderNumber = sourceNumber, Model = referenceProfile.ModelName, TargetQty = 1
            };
            db.WorkOrders.Add(sourceOrder);
            await db.SaveChangesAsync();
            var linked = await profiles.DetailAsync(referenceProfile.Id, default);
            if (linked?.SourceWorkOrder != sourceNumber || linked.SourceWorkOrderId != sourceOrder.Id ||
                linked.SourceWorkOrderFallback != null)
                throw new Exception("A newly available WO must replace the profile's fallback with its foreign key.");
            await db.WorkOrders.Where(x => x.Id == sourceOrder.Id).ExecuteDeleteAsync();
            var detached = await profiles.DetailAsync(referenceProfile.Id, default);
            if (detached?.SourceWorkOrder != sourceNumber || detached.SourceWorkOrderId != null)
                throw new Exception("Deleting a linked WO must preserve the profile source number.");
            Console.WriteLine("PASS: source WO attaches on arrival and preserves its number after deletion.");
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
            if (Directory.Exists(receipts)) Directory.Delete(receipts, recursive: true);
        }
    }
}
