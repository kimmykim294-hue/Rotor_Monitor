using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Endpoints;
using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Production.Services;

internal sealed partial class MesFlowCheck
{
    private async Task DatabaseSoakAsync(NpgsqlConnectionStringBuilder settings, RotorMonitorDbContext db,
        Func<RotorMonitorDbContext, ProductionResultService> ingestion, ProductionResultRequest template,
        string receipts, Func<Task<bool>> deliver)
    {
        if (settings.Host != "127.0.0.1" || settings.Port != 55487 || !settings.Database!.StartsWith("mes_flow_"))
            throw new InvalidOperationException("Expected isolated local fixture.");
        var builder = WebApplication.CreateBuilder(Array.Empty<string>());
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDbContext<RotorMonitorDbContext>(o => o.UseNpgsql(settings.ConnectionString));
        builder.Services.AddScoped(p => ingestion(p.GetRequiredService<RotorMonitorDbContext>()));
        builder.Services.AddScoped<ResultQueryService>();
        builder.Services.AddSingleton(TimeProvider.System);
        await using var app = builder.Build();
        app.MapGroup("").MapProductionResultEndpoints();
        await app.StartAsync();
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy=false })
            { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(30) };
        var log = Path.Combine(AppContext.BaseDirectory, $"database-{Environment.ProcessId}.jsonl");
        var baseline = sends.Count;
        int pieces = 0, gaps = 0;
        double activeSeconds = 0;
        var previous = DateTimeOffset.UtcNow;
        void Record(string stage) => File.AppendAllText(log, System.Text.Json.JsonSerializer.Serialize(new {
            stage, at=DateTimeOffset.UtcNow, activeSeconds, gaps, pieces, posts=sends.Count-baseline,
            heap=GC.GetTotalMemory(false), workingSet=Environment.WorkingSet
        }) + Environment.NewLine);
        void Tick()
        {
            var now = DateTimeOffset.UtcNow;
            var delta = (now-previous).TotalSeconds;
            previous = now;
            if (delta is < 0 or > 3) { gaps++; Record("RESUMED"); }
            else activeSeconds += Math.Min(1,delta);
        }
        try
        {
            while (true)
            {
                var serial = $"SOAK-{pieces}";
                var request = template with { EventId=Guid.NewGuid(), ResultAt=DateTimeOffset.UtcNow,
                    Production=template.Production with { WorkOrder="SOAK", SerialNumber=serial } };
                for (int copy=0; copy<2; copy++)
                {
                    using var response = await client.PostAsJsonAsync("/production-results", request);
                    if (response.StatusCode != HttpStatusCode.Accepted)
                        throw new Exception($"HTTP {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
                }
                if (!await deliver() || sends.Count != baseline+pieces+1 || !sends[^1].StartsWith(serial+"/") ||
                    Directory.Exists(receipts)) throw new Exception("MES dispatch count or receipt failure.");
                var count = await db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM mes_delivery_read d JOIN mes_wo_attempt a USING(result_id)
                    WHERE d.wo='SOAK' AND d.barcode={serial} AND d.state='SENT'
                      AND a.state=mes_attempt_state_code('ACCEPTED') AND a.dispatch_position=1
                    """).SingleAsync();
                if (count!=1) throw new Exception("Missing or duplicate accepted attempt.");
                pieces++;
                Tick();
                if (activeSeconds>=259200) { Record("PASS"); return; }
                Record("RUNNING");
                for (var i=0;i<30;i++)
                {
                    if (File.Exists(log+".stop")) { Record("STOPPED"); return; }
                    await Task.Delay(1000);
                    Tick();
                }
            }
        }
        catch { Record("FAILED"); throw; }
        finally { await app.StopAsync(); }
    }
}
