using RotorMonitor.Api.Endpoints;
using RotorMonitor.Api.Extensions;

// Scheduled tasks can start in System32. Resolve published settings beside the executable.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();
builder.Services.AddRotorMonitorApi(builder.Configuration);

var app = builder.Build();

var database = new Npgsql.NpgsqlConnectionStringBuilder(builder.Configuration.GetConnectionString("RotorMonitor"));
app.Logger.LogInformation("Environment={Environment}; DB={Host}:{Port}/{Database}; MES sync={MesSync}",
    app.Environment.EnvironmentName, database.Host, database.Port, database.Database,
    builder.Configuration.GetValue<bool>("MesArchive:ProductionSyncEnabled"));

// Database migrations are an explicit deployment step. API startup must never
// mutate a production schema or hold an unplanned table lock.
await app.WarmApplicationAsync();
app.UseRotorMonitorApi();
app.MapRotorMonitorEndpoints();

app.Run();

public partial class Program;
