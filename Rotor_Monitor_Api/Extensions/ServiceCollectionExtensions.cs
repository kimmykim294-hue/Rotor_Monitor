using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.MES.Services;
using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Planning.Services;
using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using System.Security.Cryptography;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Options;


namespace RotorMonitor.Api.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddRotorMonitorApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddProblemDetails();
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                Description = "Paste the access token returned by /auth/login. Do not include 'Bearer '."
            });
            options.OperationFilter<BearerSecurityOperationFilter>();
            options.SchemaFilter<ProductionResultSchemaFilter>();
        });
        services.AddSignalR();
        services.AddSingleton<RotorMonitor.Api.Realtime.OverviewSubscriptions>();
        services.AddSingleton<StartupReadiness>();
        services.AddHostedService(provider => provider.GetRequiredService<StartupReadiness>());
        services.AddHostedService<OverviewBroadcastWorker>();
        services.AddHostedService<MesFailureBroadcastWorker>();
        services.AddSingleton<ProductionBroadcastWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<ProductionBroadcastWorker>());
        var publicKeyPath = configuration["Authentication:PublicKeyPath"] ?? "Keys/public.key";
        var resolvedPublicKeyPath = Path.IsPathRooted(publicKeyPath)
            ? publicKeyPath : Path.Combine(AppContext.BaseDirectory, publicKeyPath);
        var publicKey = RSA.Create();
        publicKey.ImportFromPem(File.ReadAllText(resolvedPublicKeyPath));
        services.AddSingleton(publicKey);
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new RsaSecurityKey(publicKey),
                ValidateIssuer = false,
                ValidateAudience = false,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromMinutes(1),
                NameClaimType = "unique_name",
                RoleClaimType = "role"
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var token = context.Request.Query["access_token"].FirstOrDefault();
                    if (!string.IsNullOrEmpty(token) && context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                        context.Token = token;
                    return Task.CompletedTask;
                }
            };
        });
        services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            foreach (var permission in PermissionCatalog.All)
                options.AddPolicy(permission, policy => policy.RequireAuthenticatedUser()
                    .RequireAssertion(context => PermissionClaims.HasPermission(context.User, permission)));
        });
        services.Configure<ShiftScheduleOptions>(configuration.GetSection(ShiftScheduleOptions.SectionName));
        services.AddOptions<RetentionOptions>().Bind(configuration.GetSection(RetentionOptions.SectionName))
            .Validate(x => x.CompletedWorkOrderDays >= 1 && x.OperationalEventDays >= 1 &&
                x.HistoryYears is >= 1 and <= 10 && x.BatchSize is >= 1 and <= 5000 &&
                x.MaxBatchesPerRun is >= 1 and <= 100, "Invalid retention policy or batch limits.")
            .ValidateOnStart();
        // Detailed production history is a fixed minimum 90-day policy. Clamp stale
        // deployment/environment overrides (notably the former 7-day value).
        services.PostConfigure<RetentionOptions>(options =>
            options.CompletedWorkOrderDays = Math.Max(
                RetentionOptions.MinimumCompletedWorkOrderDays,
                options.CompletedWorkOrderDays));
        services.Configure<TimeOptions>(configuration.GetSection(TimeOptions.SectionName));
        services.Configure<WorkOrderApiOptions>(configuration.GetSection(WorkOrderApiOptions.SectionName));
        services.Configure<MesArchiveOptions>(configuration.GetSection(MesArchiveOptions.SectionName));
        services.AddOptions<PerformanceOptions>()
            .Bind(configuration.GetSection(PerformanceOptions.SectionName))
            .Validate(x => x.DbContextPoolSize is >= 16 and <= 1024, "DbContextPoolSize must be 16-1024.")
            .Validate(x => x.DatabaseCommandTimeoutSeconds is >= 5 and <= 300, "DatabaseCommandTimeoutSeconds must be 5-300.")
            .Validate(x => x.BatchParallelism is >= 1 and <= 32, "BatchParallelism must be 1-32.")
            .Validate(x => x.RequestTimeoutSeconds is >= 5 and <= 300, "RequestTimeoutSeconds must be 5-300.")
            .Validate(x => x.BatchRequestTimeoutSeconds is >= 30 and <= 900, "BatchRequestTimeoutSeconds must be 30-900.")
            .Validate(x => x.IngestionPermitLimit is >= 1 and <= 2000, "IngestionPermitLimit must be 1-2000.")
            .Validate(x => x.IngestionQueueLimit is >= 0 and <= 10000, "IngestionQueueLimit must be 0-10000.")
            .Validate(x => x.DashboardPermitLimit is >= 1 and <= 1000, "DashboardPermitLimit must be 1-1000.")
            .Validate(x => x.DashboardQueueLimit is >= 0 and <= 5000, "DashboardQueueLimit must be 0-5000.")
            .ValidateOnStart();
        services.AddOptions<DatabaseMonitoringOptions>()
            .Bind(configuration.GetSection(DatabaseMonitoringOptions.SectionName))
            .Validate(x => x.DatabaseSizeWarningGb > 0 && x.DeadTupleRatioWarningPercent is >= 1 and <= 100 &&
                x.MesQueueOldestWarningMinutes > 0 && x.TargetPendingWarningMinutes > 0 &&
                x.RetentionOverdueWarningMinutes > 0 && x.CheckIntervalMinutes is >= 1 and <= 60,
                "Invalid database monitoring thresholds.")
            .ValidateOnStart();
        services.AddOptions<PlanningOptions>()
            .Bind(configuration.GetSection(PlanningOptions.SectionName))
            .Validate(x => Uri.TryCreate(x.BaseUrl, UriKind.Absolute, out _) &&
                x.PageSize is >= 1 and <= 500 && x.MaximumPagesPerRun is >= 1 and <= 1000 &&
                x.MaximumSchedulesPerRun is >= 1 and <= 100000 && x.RequestTimeoutSeconds is >= 5 and <= 120 &&
                x.FullSyncHour is >= 0 and <= 23 && x.RetryMinutes is >= 1 and <= 1440 &&
                x.PreparationBatchSize is >= 1 and <= 500 && x.PreparationParallelism is >= 1 and <= 16 &&
                x.IncompleteExpirationDays is >= 1 and <= 365 &&
                x.ReadyUnusedRetentionDays is >= 1 and <= 730 &&
                x.ReceiptRetentionDays is >= 1 and <= 730 &&
                x.CleanupBatchSize is >= 1 and <= 1000,
                "Invalid planning synchronization settings.")
            .ValidateOnStart();
        services.AddOptions<JobControlOptions>()
            .Bind(configuration.GetSection(JobControlOptions.SectionName))
            .Validate(x => x.MesDeliveryParallelism is >= 1 and <= 32 && x.MesDeliveryBatchSize is >= 1 and <= 256 &&
                x.MesRetryBaseSeconds is >= 5 and <= 3600 && x.MesRetryMaximumMinutes is >= 1 and <= 1440 &&
                x.MesVerificationSeconds is >= 10 and <= 30 && x.MesFailureThreshold is >= 2 and <= 20 &&
                x.MesPauseSeconds is >= 5 and <= 600 &&
                x.StaleHeartbeatMinutes is >= 2 and <= 120, "Invalid job-control settings.")
            .ValidateOnStart();
        services.AddMemoryCache();
        services.AddSingleton<HistoricalDashboardCache>();
        var configuredKeyRingPath = configuration["DataProtection:KeyRingPath"];
        var keyRingPath = string.IsNullOrWhiteSpace(configuredKeyRingPath)
            ? Path.Combine(AppContext.BaseDirectory, "DataProtection-Keys")
            : Path.GetFullPath(configuredKeyRingPath);
        Directory.CreateDirectory(keyRingPath);
        var dataProtection = services.AddDataProtection()
            .SetApplicationName("RotorMonitor")
            .PersistKeysToFileSystem(new DirectoryInfo(keyRingPath));
        if (OperatingSystem.IsWindows())
            dataProtection.ProtectKeysWithDpapi(protectToLocalMachine: true);
        services.AddSingleton<PerformanceMetrics>();
        services.AddSingleton<PerformanceDbCommandInterceptor>();
        services.AddResponseCompression();
        var performance = configuration.GetSection(PerformanceOptions.SectionName).Get<PerformanceOptions>() ?? new();
        services.AddRequestTimeouts(options =>
        {
            options.DefaultPolicy = new Microsoft.AspNetCore.Http.Timeouts.RequestTimeoutPolicy
            {
                Timeout = TimeSpan.FromSeconds(performance.RequestTimeoutSeconds)
            };
            options.AddPolicy("batch", TimeSpan.FromSeconds(performance.BatchRequestTimeoutSeconds));
        });
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("ingestion", context => RateLimitPartition.GetConcurrencyLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = performance.IngestionPermitLimit,
                    QueueLimit = performance.IngestionQueueLimit,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                }));
            options.AddPolicy("dashboard", context => RateLimitPartition.GetConcurrencyLimiter(
                context.User.Identity?.Name ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = performance.DashboardPermitLimit,
                    QueueLimit = performance.DashboardQueueLimit,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                }));
        });
        services.AddSingleton(TimeProvider.System);
        services.AddProductionModule();
        services.AddPlanningModule();
        services.AddMonitoringModule();
        services.AddInfrastructureModule();
        services.AddMESModule();
        services.AddHttpContextAccessor();
        services.AddHostedService<MonthlyRankingWorker>();
        services.AddHostedService<DatabaseMonitoringWorker>();
        services.AddHostedService<PlanningSyncWorker>();
        services.AddHostedService<PlanningPreparationWorker>();
        services.AddHostedService<RetentionWorker>();
        services.AddHostedService<ProductionIssueWorker>();
        services.AddHostedService<MesDeliveryWorker>();
        services.AddHostedService<MesYieldAuditWorker>();
        services.AddHostedService<VerifiedRouteRecoveryWorker>();
        services.AddHostedService<WorkOrderGroupBackfillWorker>();
        services.AddHttpClient<ExternalWorkOrderClient>((provider, client) =>
        {
            var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<WorkOrderApiOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        });
        services.AddHttpClient("MesAuthentication", (provider, client) =>
        {
            var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<MesArchiveOptions>>().Value;
            client.BaseAddress = new Uri(options.AuthenticationBaseUrl, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
            client.MaxResponseContentBufferSize = options.MaximumResponseMegabytes * 1024L * 1024L;
        });
        static void ConfigureMesData(IServiceProvider provider, HttpClient client)
        {
            var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<MesArchiveOptions>>().Value;
            client.BaseAddress = new Uri(options.DataBaseUrl, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
            client.MaxResponseContentBufferSize = options.MaximumResponseMegabytes * 1024L * 1024L;
        }
        services.AddHttpClient("MesData", ConfigureMesData).AddHttpMessageHandler<MesTrafficHandler>();
        services.AddHttpClient("MesProductionWrite", ConfigureMesData)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { UseCookies = false })
            .AddHttpMessageHandler<MesTrafficHandler>();
        services.AddHttpClient<PlanningApiClient>((provider, client) =>
        {
            var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<PlanningOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
            client.MaxResponseContentBufferSize = 20 * 1024 * 1024;
        });
        services.AddHttpClient("AuthApi", client =>
        {
            client.BaseAddress = new Uri(configuration["Authentication:ApiBaseUrl"] ?? "http://10.204.212.28:15000/");
            client.Timeout = TimeSpan.FromSeconds(10);
        });
        services.AddHttpClient("AccountProfileApi", client =>
        {
            client.BaseAddress = new Uri(configuration["Authentication:ApiBaseUrl"] ?? "http://10.204.212.28:15000/");
            client.Timeout = TimeSpan.FromSeconds(3);
            client.MaxResponseContentBufferSize = 2 * 1024 * 1024;
        });
        var rotorMonitorConnection = configuration.GetConnectionString("RotorMonitor");
        if (string.IsNullOrWhiteSpace(rotorMonitorConnection))
            throw new InvalidOperationException(
                "ConnectionStrings:RotorMonitor is required. Set the ConnectionStrings__RotorMonitor environment variable.");
        // Carve the worker budget out of the configured per-instance connection ceiling.
        var requestPool = new Npgsql.NpgsqlConnectionStringBuilder(rotorMonitorConnection);
        var available = requestPool.MaxPoolSize - Math.Max(1, requestPool.MinPoolSize);
        var workerLimit = configuration.GetValue("Performance:WorkerConnections",
            Math.Min(16, Math.Min(available, Math.Max(2, requestPool.MaxPoolSize / 4))));
        if (workerLimit < 2 || workerLimit > available || requestPool.MaxPoolSize - workerLimit < 2)
            throw new InvalidOperationException("Both database pools require at least two connections, including the MES advisory session.");
        requestPool.MaxPoolSize -= workerLimit;
        services.AddPooledDbContextFactory<RotorMonitorDbContext>((provider, options) =>
            options.UseNpgsql(requestPool.ConnectionString, npgsql =>
                    npgsql.CommandTimeout(performance.DatabaseCommandTimeoutSeconds))
                .AddInterceptors(provider.GetRequiredService<PerformanceDbCommandInterceptor>(), provider.GetRequiredService<PerformanceMetrics>().Requests),
            performance.DbContextPoolSize);
        services.AddScoped<WorkerDatabaseScope>();
        services.AddSingleton(provider =>
        {
            var builder = new Npgsql.NpgsqlConnectionStringBuilder(rotorMonitorConnection);
            var limit = workerLimit;
            builder.ApplicationName = "RotorMonitor.Workers";
            builder.MinPoolSize = 0;
            builder.MaxPoolSize = limit;
            var interceptor = provider.GetRequiredService<PerformanceDbCommandInterceptor>();
            var options = new DbContextOptionsBuilder<RotorMonitorDbContext>()
                .UseNpgsql(builder.ConnectionString, pg => pg.CommandTimeout(performance.DatabaseCommandTimeoutSeconds))
                .AddInterceptors(interceptor, provider.GetRequiredService<PerformanceMetrics>().Workers).Options;
            return new Microsoft.EntityFrameworkCore.Infrastructure.PooledDbContextFactory<RotorMonitorDbContext>(options, limit);
        });
        services.AddScoped(provider => provider.GetRequiredService<WorkerDatabaseScope>().Background
            ? provider.GetRequiredService<Microsoft.EntityFrameworkCore.Infrastructure.PooledDbContextFactory<RotorMonitorDbContext>>().CreateDbContext()
            : provider.GetRequiredService<IDbContextFactory<RotorMonitorDbContext>>().CreateDbContext());
        var allowedOrigins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        services.AddCors(options => options.AddDefaultPolicy(policy =>
            policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod().AllowCredentials().WithExposedHeaders("ETag")));
        return services;
    }
}
