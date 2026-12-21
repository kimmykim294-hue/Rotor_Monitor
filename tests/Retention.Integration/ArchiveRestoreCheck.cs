using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Endpoints;

internal static class ArchiveRestoreCheck
{
    // Only call from the disposable retention harness. PostgreSQL tools inherit the
    // password through the environment, never through a logged command argument.
    public static async Task RunAsync(string connection,string wo,string process,string machine)
    {
        var source = new NpgsqlConnectionStringBuilder(connection);
        if (source.Host is not ("localhost" or "127.0.0.1") ||
            !source.Database!.StartsWith("retention_audit_", StringComparison.Ordinal))
            throw new InvalidOperationException("Archive restore checks require a disposable local fixture.");
        var target = new NpgsqlConnectionStringBuilder(connection)
        {
            Database = "retention_restore_" + Guid.NewGuid().ToString("N"), Pooling = false
        };
        var bin = Environment.GetEnvironmentVariable("PG_BIN") ?? "";
        var backup = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".dump");
        async Task Tool(string command, params string[] arguments)
        {
            var info = new ProcessStartInfo(Path.Combine(bin,command))
            {
                UseShellExecute=false, CreateNoWindow=true, RedirectStandardError=true
            };
            info.Environment["PGHOST"]=source.Host;
            info.Environment["PGPORT"]=source.Port.ToString();
            info.Environment["PGUSER"]=source.Username;
            info.Environment["PGPASSWORD"]=source.Password;
            foreach (var arg in arguments) info.ArgumentList.Add(arg);
            using var tool=Process.Start(info) ?? throw new InvalidOperationException(command);
            var error=await tool.StandardError.ReadToEndAsync();
            await tool.WaitForExitAsync();
            if(tool.ExitCode!=0) throw new InvalidOperationException(command+" failed. "+error);
        }
        try
        {
            await Tool("pg_dump","-w","-Fc","-f",backup,source.Database);
            await Tool("createdb","-w",target.Database);
            await using var cleanup=new IsolatedRetentionDatabase(target.ConnectionString);
            await Tool("pg_restore","-w","--exit-on-error","--no-owner","--no-acl","-d",target.Database,backup);
            var method=typeof(WorkOrderEndpoints).GetMethod("ReadArchiveAsync",BindingFlags.Static|BindingFlags.NonPublic)!;
            await Task.WhenAll(Enumerable.Range(0,12).Select(async index =>
            {
                await using var db=new RotorMonitorDbContext(new DbContextOptionsBuilder<RotorMonitorDbContext>()
                    .UseNpgsql(target.ConnectionString).Options);
                var result=await (Task<IResult>)method.Invoke(null,[wo,process,machine,1+index%2,db,CancellationToken.None])!;
                var data=JsonSerializer.SerializeToElement(((IValueHttpResult)result).Value);
                if(data.GetProperty("items").GetArrayLength()!=2 || data.GetProperty("pages").GetInt32()!=2)
                    throw new InvalidDataException("Unexpected restored detail count.");
            }));
        }
        finally { File.Delete(backup); }
    }
}
