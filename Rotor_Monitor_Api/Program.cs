using RotorMonitor.Api.Endpoints;
using RotorMonitor.Api.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();
builder.Services.AddRotorMonitorApi(builder.Configuration);

var app = builder.Build();

await app.InitializeDatabaseAsync();
app.UseRotorMonitorApi();
app.MapRotorMonitorEndpoints();

app.Run();

public partial class Program;
