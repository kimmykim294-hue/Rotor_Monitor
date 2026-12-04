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

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false)
    {
        BaseAddress = new Uri("http://mes-test.invalid/")
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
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
                ? """{"data":[{"model_NAME":"MES-FLOW-TEST","group_NAME":"ROTOR_BALANCE"}]}"""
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
            foreach (var group in new[] { "BALANCING", "ROTOR_BALANCE" })
                db.MesGroupCatalog.Add(new() { GroupName = group, ProcessType = Process, Status = "ACTIVE", CreatedAt = now, UpdatedAt = now });
            await db.SaveChangesAsync();
            var ingest = ingestion(db);
            var pass = new ProductionResultRequest(Guid.NewGuid(), now,
                new MachinePayload("TEST", "TEST", "STF_08", "TEST", "02-11-22-33-44-55"),
                new ProductionPayload(wo, "PASS-1", "3816968500M", "ROTOR ASSY MES-FLOW-TEST"), null,
                new ProductionResultPayload("PASS", 10, null, null), null, null, Process);
            await ingest.AcceptAsync(pass, default);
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
                """SELECT state AS "Value" FROM mes_delivery ORDER BY result_id""").ToArrayAsync();
            if (!(await States()).SequenceEqual(["WAITING_PROFILE", "WAITING_PROFILE", "EXCLUDED_NG"]))
                throw new Exception("Unexpected ingestion states.");
            using var worker = new MesDeliveryWorker(provider.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<MesDeliveryWorker>.Instance);
            var deliver = typeof(MesDeliveryWorker).GetMethod("DeliverNextAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Task<bool> Next(bool prepareOnly = false) => (Task<bool>)deliver.Invoke(worker,
                [now.AddMinutes(5), CancellationToken.None, prepareOnly])!;
            if (!await Next(true) || !await Next(true))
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
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
            if (Directory.Exists(receipts)) Directory.Delete(receipts, recursive: true);
        }
    }
}
