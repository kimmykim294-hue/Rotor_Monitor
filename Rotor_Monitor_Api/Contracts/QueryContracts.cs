namespace RotorMonitor.Api.Contracts;

public sealed class ResultQueryParameters
{
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 50;
    public string? Cursor { get; init; }
    public bool? IncludeTotal { get; init; }
    public bool? IncludeTestCycleTime { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    public string? Result { get; init; }
    public string? SerialNumber { get; init; }
    public string? WorkOrder { get; init; }
    public string? MacAddress { get; init; }
    public string? ProcessType { get; init; }
    public string? Shift { get; init; }
    public string? Search { get; init; }
    public string? Sort { get; init; }
}

public class DashboardRangeParameters
{
    public bool Summary { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }
    public string? ProcessType { get; init; }
}

public sealed class MachineDashboardQueryParameters : DashboardRangeParameters
{
    public bool IncludeOpCycleTime { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 10;
    public string? Search { get; init; }
    public string? Status { get; init; }
}

public sealed class WorkOrderDashboardQueryParameters
{
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 10;
    public string? Search { get; init; }
    public string? ProcessType { get; init; }
}

public sealed class ProductionOutputParameters : DashboardRangeParameters
{
    public string Bucket { get; init; } = "hour";
    public string? MachineId { get; init; }
}

public sealed class ParameterTrendParameters : DashboardRangeParameters
{
    public string Parameter { get; init; } = "RPM_Ref";
    public string Bucket { get; init; } = "hour";
}

public sealed class ProductionRunQueryParameters
{
    public string? ProcessType { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}

public sealed class MachineActivityQueryParameters
{
    public string? ProcessType { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 15;
}
