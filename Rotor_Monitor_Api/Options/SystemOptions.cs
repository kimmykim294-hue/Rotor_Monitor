namespace RotorMonitor.Api.Options;

public sealed class ShiftScheduleOptions
{
    public const string SectionName = "ShiftSchedule";
    public TimeOnly DayStart { get; set; } = new(7, 40);
    public TimeOnly DayEnd { get; set; } = new(19, 10);
    public TimeOnly NightStart { get; set; } = new(19, 40);
    public TimeOnly NightEnd { get; set; } = new(7, 10);
}

public sealed class RetentionOptions
{
    public const string SectionName = "Retention";
    public const int MinimumCompletedWorkOrderDays = 90;
    public int CompletedWorkOrderDays { get; set; } = 90;
    public int OperationalEventDays { get; set; } = 30;
    public int HistoryYears { get; set; } = 1;
    public int BatchSize { get; set; } = 1000;
    public int MaxBatchesPerRun { get; set; } = 50;
}

public sealed class TimeOptions
{
    public const string SectionName = "Time";
    public string PlantTimeZoneId { get; set; } = "Asia/Bangkok";
    public int RunningWorkOrderInactivityMinutes { get; set; } = 30;
}

public sealed class WorkOrderApiOptions
{
    public const string SectionName = "WorkOrderApi";
    public string BaseUrl { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 10;
}

public sealed class MesArchiveOptions
{
    public bool ProductionSyncEnabled { get; set; }
    public const string SectionName = "MesArchive";
    public string AuthenticationBaseUrl { get; set; } = "";
    public string DataBaseUrl { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 45;
    public int MaximumWindowMinutes { get; set; } = 60;
    public int MaximumRecords { get; set; } = 5000;
    public int MaximumResponseMegabytes { get; set; } = 25;
    public int CacheMinutes { get; set; } = 10;
    public int ProductionSyncMinutes { get; set; } = 10;
    public int ProductionSyncBatchSize { get; set; } = 100;
}

public sealed class PerformanceOptions
{
    public const string SectionName = "Performance";
    public int DbContextPoolSize { get; set; } = 64;
    public int DatabaseCommandTimeoutSeconds { get; set; } = 30;
    public int BatchParallelism { get; set; } = 8;
    public int RequestTimeoutSeconds { get; set; } = 30;
    public int BatchRequestTimeoutSeconds { get; set; } = 120;
    public int IngestionPermitLimit { get; set; } = 32;
    public int IngestionQueueLimit { get; set; } = 200;
    public int DashboardPermitLimit { get; set; } = 50;
    public int DashboardQueueLimit { get; set; } = 100;
    public bool WarmOverviewOnStartup { get; set; } = true;
}
