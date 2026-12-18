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
using RotorMonitor.Api.Services;

internal sealed class MesFlowCheck : HttpMessageHandler, IHttpClientFactory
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
    private bool timeoutOnSend;
    private bool recommendationMissing;
    private bool recommendationQuantityInvalid;
    private int testDataReads;
    private bool lineLocked;
    private bool moFull;
    private string? fullResponse;
    private bool moUnavailable;
    private int targetDetailCalls;

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false)
    {
        BaseAddress = new Uri("http://mes-test.invalid/")
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/mes/get-test-data") testDataReads++;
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
                data = scenarioRecorded.Select(group => new { model_NAME = Model, group_NAME = group, pass_QTY = sends.Count(x => x.StartsWith(scenarioWo + "-") && x.Contains("/" + group + "/")).ToString() }).ToArray() }));
        }
        if (scenarioWo != null && path == "/mes/tdc/get-line-info")
            return Reply(HttpStatusCode.OK, JsonSerializer.Serialize(scenarioGroups.Select(group => new
                { LINE_NAME = "STF_08", SECTION_NAME = "ROTOR", GROUP_NAME = group, STATION_NAME = group }).ToArray()));
        if (scenarioWo?.StartsWith("FIX-") == true && scenarioWo != "FIX-ROUTE" && path == "/mes/get-test-data")
            return Reply(HttpStatusCode.OK, JsonSerializer.Serialize(new { success = true,
                data = scenarioRecorded.Select(g => new { MO_NUMBER = scenarioWo, SERIAL_NUMBER = scenarioWo + "-0",
                    GROUP_NAME = g, LINE_NAME = "STF_08", STATION_NAME = g, RESULT = "PASS" }) }));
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
        sends.Add($"{fields[0]}/{fields[5]}/{fields[6]}/{fields[8]}");
        if (lineLocked)
            return Reply(HttpStatusCode.BadRequest, """{"error":"LINE AND MODEL LOCKED - Rule of group accumulative failure triggered, 3 times in 1 Hours"}""");
        if (scenarioWo != null)
        {
            if (scenarioWo == "FIX-REJECT" && fields[5] == "ROTOR1")
                return Reply(HttpStatusCode.BadRequest, """{"error":"Invalid group"}""");
            if (scenarioWo.StartsWith("TWIN-") && !scenarioGroups.Contains(fields[5]))
                return Reply(HttpStatusCode.BadRequest, """{"error":"Group unavailable on this line"}""");
            if (timeoutOnSend) throw new TaskCanceledException("Simulated MES timeout");
            if (fullResponse != null) return Reply(HttpStatusCode.BadRequest, fullResponse);
            if (moFull) return Reply(HttpStatusCode.OK, """{"result":"OK","description":"MO_HAS_FULL"}""");
            if (moUnavailable) return Reply(HttpStatusCode.BadRequest, """{"error":"FAIL:MO IS NOT INLINE OR CLOSED"}""");
            if (fields[5] != silentGroup) scenarioRecorded.Add(fields[5]);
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
            provider.GetRequiredService<MesSessionStore>(), fake, TimeProvider.System, config, null!));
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
            await ingest.AcceptAsync(pass, default);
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

            if (Environment.GetCommandLineArgs().Contains("--route-recovery"))
            {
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

            async Task Side(string order, string side, int count)
            {
                for (var index = 0; index < count; index++)
                    await ingest.AcceptAsync(pass with { EventId = Guid.NewGuid(), Production = pass.Production with
                        { WorkOrder = order, SerialNumber = $"{order}-{side}-{index}", PartNo = $"PART-{side}", PartName = $"ROTOR ASSY MODEL ({side})" } }, default);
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
                await Scenario("STALE-YIELD", 2, 2, ["ROTOR1"], 2);
                await Next();
                var verifiedSends = fake.sends.Count;
                fake.scenarioRecorded.Clear();
                fake.scenarioRecorded.Add("BALANCING");
                await Next();
                if (!(await OrderStates("STALE-YIELD")).SequenceEqual(["SENT","NEEDS_REVIEW"]) ||
                    fake.sends.Count != verifiedSends)
                    throw new Exception("A saved route absent from WO yield must stop before another send.");
                Console.WriteLine("PASS: previously verified group absent from yield blocks the next send.");
            }
            await Scenario("MANUAL", 2, 2, ["ROTOR1"], 1);
            var manualId = await db.ProductionResultEvents.AsNoTracking().Where(x => x.SerialNumber == "MANUAL-0").Select(x => x.Id).SingleAsync();
            before = fake.sends.Count;
            var manual = JsonSerializer.SerializeToElement(await profiles.SendManualAsync(manualId, [new("STF_08", "ROTOR", "ROTOR1", "ROTOR1")], default));
            if (manual.GetProperty("state").GetString() != "SENT" || fake.sends.Count != before + 1)
                throw new Exception("Manual delivery must use the same verified plan and quota.");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE mes_delivery SET state=mes_delivery_state_code('SENDING') WHERE result_id={manualId}");
            await Next();
            if (!(await OrderStates("MANUAL")).SequenceEqual(["SENT"]) || fake.sends.Count != before + 1)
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
