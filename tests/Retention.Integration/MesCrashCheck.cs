using RotorMonitor.Api.MES.Services;
using RotorMonitor.Api.Monitoring.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;

using System.Net;
using System.Net.Sockets;
using System.Reflection;

internal sealed partial class MesFlowCheck
{
    private static async Task OnceAsync(IServiceProvider provider)
    {
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();
        using var worker = new MesDeliveryWorker(scopes, Options.Create(new JobControlOptions()),
            new SystemJobMonitor(scopes, TimeProvider.System, NullLogger<SystemJobMonitor>.Instance),
            NullLogger<MesDeliveryWorker>.Instance);
        var next = typeof(MesDeliveryWorker).GetMethod("DeliverNextAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
        if (!await (Task<bool>)next.Invoke(worker, [DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None, false])!)
            throw new Exception("No eligible delivery during crash test.");
    }

    internal static async Task RunSenderAsync(NpgsqlConnectionStringBuilder settings)
    {
        var port = int.Parse(Environment.GetEnvironmentVariable("ROTOR_CRASH_PORT")!);
        if (settings.Host != "127.0.0.1" || settings.Database is not string name ||
            !name.StartsWith("mes_flow_") || !Guid.TryParseExact(name[9..], "N", out _) || port < 1024 || port > 65535)
            throw new Exception("Expected isolated local MES fixture.");
        using var fake = new MesFlowCheck { crashPort = port };
        var protection = new EphemeralDataProtectionProvider();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
            ["MesArchive:TrialSendUrl"] = $"http://127.0.0.1:{port}/trial",
        }).Build();
        var services = new ServiceCollection();
        services.AddDbContext<RotorMonitorDbContext>(b => b.UseNpgsql(settings.ConnectionString));
        services.AddScoped(p => new MesSessionStore(p.GetRequiredService<RotorMonitorDbContext>(),fake,protection,TimeProvider.System));
        services.AddScoped(p => new ModelProfileService(p.GetRequiredService<RotorMonitorDbContext>(),
            p.GetRequiredService<MesSessionStore>(),fake,TimeProvider.System,config));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MesSessionStore>().LoginAsync("test","test",
            new DefaultHttpContext(), default, "test",DateTimeOffset.UtcNow.AddHours(1));
        await OnceAsync(provider);
    }

    private static async Task CheckCrashAsync(NpgsqlConnectionStringBuilder settings, RotorMonitorDbContext db,
        IServiceProvider provider, MesFlowCheck fake)
    {
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var info = new System.Diagnostics.ProcessStartInfo("dotnet") { UseShellExecute=false, CreateNoWindow=true };
        info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        info.ArgumentList.Add("--check-mes-flow");
        info.ArgumentList.Add("--crash-sender");
        info.Environment["ConnectionStrings__RotorMonitor"] = settings.ConnectionString;
        info.Environment["ROTOR_CRASH_PORT"] = ((IPEndPoint)listener.LocalEndpoint).Port.ToString();
        using var child = System.Diagnostics.Process.Start(info)!;
        using var cleanup = stop.Token.Register(() => { if (!child.HasExited) child.Kill(); });
        using var socket = await listener.AcceptTcpClientAsync(stop.Token);
        using var reader = new StreamReader(socket.GetStream());
        try
        {
            var body = new System.Text.StringBuilder();
            while (!body.ToString().Contains("PASS-1"))
            {
                var buffer = new char[4096];
                var n = await reader.ReadAsync(buffer.AsMemory(),stop.Token);
                if (n == 0 || body.Length > 65536) throw new Exception("Missing loopback POST");
                body.Append(buffer,0,n);
            }
            if (!body.ToString().StartsWith("POST /trial ")) throw new Exception("Expected HTTP POST.");
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync();
        }
        await OnceAsync(provider);
        var state = await db.Database.SqlQueryRaw<string>("""SELECT state AS "Value" FROM mes_delivery_read""").SingleAsync();
        if (fake.sends.Count != 0 || state != "UNVERIFIED") throw new Exception($"Unexpected recovery {state}, sends {fake.sends.Count}");
        Console.WriteLine("PASS: killed isolated sender during local HTTP POST. Recovery held the serial without replay.");
    }
}
