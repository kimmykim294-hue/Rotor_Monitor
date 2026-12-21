using RotorMonitor.Api.Planning.Services;
using RotorMonitor.Api.Production.Services;
using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Validation;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed partial class DashboardQueryService(
    RotorMonitorDbContext db,
    IMemoryCache cache,
    TimeProvider timeProvider,
    IOptions<TimeOptions> timeOptions,
    IHttpClientFactory? clients = null, IHttpContextAccessor? httpContext = null,
    ILogger<DashboardQueryService>? logger = null, IServiceScopeFactory? scopes = null,
    IOptions<RetentionOptions>? retentionOptions = null,
    WorkOrderCompletionNotifier? completionNotifier = null,
    HistoricalDashboardCache? historicalCache = null)
{
    private sealed record DeliveryLockInfo(string Wo, string HoldState, DateTimeOffset LockedAt, DateTimeOffset LastAttemptAt,
        DateTimeOffset NextRetryAt, long RetryCount, string LastResponse, long Sent, long Outstanding);

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> OverviewLocks = new();
    private static readonly TimeSpan OverviewCacheDuration = TimeSpan.FromSeconds(2);
    private static readonly HashSet<string> TrendParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        "P1_mass", "P1_Phase", "P2_mass", "P2_Phase", "ST_mass", "ST_Phase",
        "RPM_Ref", "RPM_Max", "RPM_Min", "Gav", "Ang"
    };
    private readonly TimeSpan _plantOffset = TimeZoneInfo
        .FindSystemTimeZoneById(timeOptions.Value.PlantTimeZoneId).BaseUtcOffset;

    public static string? ValidateRange(DashboardRangeParameters parameters)
    {
        if (parameters.ProcessType is not null && !ProductionProcesses.All.Contains(ProductionProcesses.Normalize(parameters.ProcessType)))
            return "Unsupported processType.";
        if (parameters.From is { } from && !UtcTimestampValidator.IsUtc(from))
            return "from must be a UTC timestamp ending with Z.";
        if (parameters.To is { } to && !UtcTimestampValidator.IsUtc(to))
            return "to must be a UTC timestamp ending with Z.";
        if (parameters.From > parameters.To) return "from must be earlier than or equal to to.";
        if (parameters.From is { } rangeFrom && parameters.To is { } rangeTo &&
            rangeTo - rangeFrom > TimeSpan.FromDays(366))
            return "date range cannot exceed 366 days.";
        return null;
    }

    public static string? ValidateOutput(ProductionOutputParameters parameters)
    {
        var error = ValidateRange(parameters);
        if (error is not null) return error;
        var bucket = parameters.Bucket.Trim().ToLowerInvariant();
        if (bucket is not ("hour" or "day")) return "bucket must be hour or day.";
        if (bucket == "hour" && parameters.From is { } from && parameters.To is { } to &&
            to - from > TimeSpan.FromDays(7))
            return "hour bucket range cannot exceed 7 days; use day bucket for longer periods.";
        return null;
    }

    public static string? ValidateMachines(MachineDashboardQueryParameters parameters)
    {
        var error = ValidateRange(parameters);
        if (error is not null) return error;
        if (parameters.Page < 1) return "page must be at least 1.";
        if (parameters.PageSize is < 1 or > 100) return "pageSize must be between 1 and 100.";
        if (string.IsNullOrWhiteSpace(parameters.Status) || parameters.Status == "MOVED") return null;
        return MachineStatus.TryNormalize(parameters.Status, out _)
            ? null : "status must be ONLINE, OFFLINE, IDLE, MAINTENANCE, CALCULATE, or ALARM (or RUN, STANDBY, ERROR).";
    }

    public static string? ValidateWorkOrders(WorkOrderDashboardQueryParameters parameters)
    {
        if (parameters.Page < 1) return "page must be at least 1.";
        if (parameters.PageSize is < 1 or > 100) return "pageSize must be between 1 and 100.";
        if (!ProductionProcesses.All.Contains(ProductionProcesses.Normalize(parameters.ProcessType)))
            return "processType must be ACTIVE_BALANCE or AUTO_INSERT_MAGNET_RUBBER.";
        return null;
    }

    public async Task<object> GetMachinesAsync(
        MachineDashboardQueryParameters parameters,
        CancellationToken cancellationToken)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        var (from, to) = ResolveRange(parameters);
        var search = parameters.Search?.Trim();
        var query = db.Machines.AsNoTracking();
        var processType = ProductionProcesses.Normalize(parameters.ProcessType);
        query = query.Where(x => x.ProcessType == processType ||
            db.MachineProcessStates.Any(p => p.MachineRefId == x.Id && p.ProcessType == processType));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var normalizedSearch = search.ToUpperInvariant();
            var exactMachineMatch = await query.AnyAsync(machine =>
                machine.MachineId.ToUpper() == normalizedSearch ||
                machine.MachineName.ToUpper() == normalizedSearch ||
                (machine.DeviceName != null && machine.DeviceName.ToUpper() == normalizedSearch), cancellationToken);
            if (exactMachineMatch)
                query = query.Where(machine =>
                    machine.MachineId.ToUpper() == normalizedSearch ||
                    machine.MachineName.ToUpper() == normalizedSearch ||
                    (machine.DeviceName != null && machine.DeviceName.ToUpper() == normalizedSearch));
            else
            {
                var pattern = $"%{search}%";
                query = query.Where(machine =>
                    EF.Functions.ILike(machine.MachineId, pattern) ||
                    EF.Functions.ILike(machine.MachineName, pattern) ||
                    (machine.Location != null && EF.Functions.ILike(machine.Location, pattern)) ||
                    (machine.DeviceName != null && EF.Functions.ILike(machine.DeviceName, pattern)) ||
                    db.MachineProcessStates.Any(p => p.MachineRefId == machine.Id && p.ProcessType == processType &&
                        ((p.GroupName != null && EF.Functions.ILike(p.GroupName, pattern)) ||
                         (p.StationName != null && EF.Functions.ILike(p.StationName, pattern)) ||
                         (p.LineName != null && EF.Functions.ILike(p.LineName, pattern)))) ||
                    db.MachineProcessStates.Any(state => state.MachineRefId == machine.Id &&
                        state.ProcessType == processType && state.CurrentWorkOrderRefId != null &&
                        state.CurrentWorkOrderRecord != null &&
                        (EF.Functions.ILike(state.CurrentWorkOrderRecord.WorkOrderNumber, pattern) ||
                         EF.Functions.ILike(state.CurrentWorkOrderRecord.Model, pattern))));
            }
        }

        var allCount = await query.CountAsync(cancellationToken);
        var movedCount = await query.CountAsync(x => x.ProcessType != processType, cancellationToken);
        var activeQuery = query.Where(x => x.ProcessType == processType);
        var heartbeatCutoff = timeProvider.GetUtcNow() - MachineStatus.HeartbeatTimeout;
        var onlineCount = await activeQuery.CountAsync(machine => db.MachineStates.Any(state =>
            state.MachineRefId == machine.Id && state.LastHeartbeatAt >= heartbeatCutoff &&
            state.Status == MachineStatus.Run), cancellationToken);
        var alarmCount = await activeQuery.CountAsync(machine => db.MachineStates.Any(state =>
            state.MachineRefId == machine.Id && state.LastHeartbeatAt >= heartbeatCutoff &&
            state.Status == MachineStatus.Error), cancellationToken);
        var maintenanceCount = await activeQuery.CountAsync(machine => db.MachineStates.Any(state =>
            state.MachineRefId == machine.Id && state.LastHeartbeatAt >= heartbeatCutoff &&
            state.Status == "MAINTENANCE"), cancellationToken);
        var calculateCount = await activeQuery.CountAsync(machine => db.MachineStates.Any(state =>
            state.MachineRefId == machine.Id && state.LastHeartbeatAt >= heartbeatCutoff &&
            state.Status == MachineStatus.Calculate), cancellationToken);
        var idleCount = await activeQuery.CountAsync(machine => db.MachineStates.Any(state =>
            state.MachineRefId == machine.Id && state.LastHeartbeatAt >= heartbeatCutoff &&
            state.Status == MachineStatus.Standby), cancellationToken);
        var offlineCount = Math.Max(0, allCount - movedCount - onlineCount - idleCount - maintenanceCount - calculateCount - alarmCount);
        if (parameters.Status == "MOVED") query = query.Where(x => x.ProcessType != processType);
        else if (!string.IsNullOrWhiteSpace(parameters.Status)) query = activeQuery;

        var normalizedStatus = MachineStatus.TryNormalize(parameters.Status, out var status) ? status : null;
        if (normalizedStatus == MachineStatus.Run)
            query = query.Where(machine => db.MachineStates.Any(state => state.MachineRefId == machine.Id &&
                state.LastHeartbeatAt >= heartbeatCutoff &&
                state.Status == MachineStatus.Run));
        else if (normalizedStatus == MachineStatus.Error)
            query = query.Where(machine => db.MachineStates.Any(state => state.MachineRefId == machine.Id &&
                state.LastHeartbeatAt >= heartbeatCutoff &&
                state.Status == MachineStatus.Error));
        else if (normalizedStatus == MachineStatus.Maintenance)
            query = query.Where(machine => db.MachineStates.Any(state => state.MachineRefId == machine.Id &&
                state.LastHeartbeatAt >= heartbeatCutoff && state.Status == "MAINTENANCE"));
        else if (normalizedStatus == MachineStatus.Calculate)
            query = query.Where(machine => db.MachineStates.Any(state => state.MachineRefId == machine.Id &&
                state.LastHeartbeatAt >= heartbeatCutoff && state.Status == MachineStatus.Calculate));
        else if (normalizedStatus == MachineStatus.Standby)
            query = query.Where(machine => db.MachineStates.Any(state => state.MachineRefId == machine.Id &&
                state.LastHeartbeatAt >= heartbeatCutoff &&
                state.Status == MachineStatus.Standby));
        else if (normalizedStatus == MachineStatus.Offline)
            query = query.Where(machine => !db.MachineStates.Any(state => state.MachineRefId == machine.Id) ||
                db.MachineStates.Any(state => state.MachineRefId == machine.Id &&
                    (state.LastHeartbeatAt < heartbeatCutoff || state.Status == "OFFLINE")));

        var total = await query.CountAsync(cancellationToken);
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)parameters.PageSize));
        // MachineName is the operator-facing identifier (for example MC-2). Sort
        // naturally before paging so MC-10 does not appear between MC-1 and MC-2.
        var sortByStatus = string.IsNullOrWhiteSpace(parameters.Status);
        var machineDirectory = await (
            from machine in query
            join state in db.MachineStates.AsNoTracking() on machine.Id equals state.MachineRefId into states
            from state in states.DefaultIfEmpty()
            select new { machine.MachineId, machine.MachineName, machine.ProcessType,
                Status = state == null ? null : state.Status,
                LastHeartbeatAt = state == null ? (DateTimeOffset?)null : state.LastHeartbeatAt })
            .ToListAsync(cancellationToken);
        var machineIds = machineDirectory
            .OrderBy(x => sortByStatus
                ? x.ProcessType != processType ? 6 : EffectiveStatus(x.Status, x.LastHeartbeatAt, heartbeatCutoff) switch
                {
                    MachineStatus.Calculate => 0,
                    MachineStatus.Run => 1,
                    MachineStatus.Error => 2,
                    MachineStatus.Standby => 3,
                    MachineStatus.Maintenance => 4,
                    _ => 5
                }
                : 0)
            .ThenBy(x => x.MachineName, NaturalMachineNameComparer.Instance)
            .ThenBy(x => x.MachineId, StringComparer.OrdinalIgnoreCase)
            .Skip((parameters.Page - 1) * parameters.PageSize).Take(parameters.PageSize)
            .Select(x => x.MachineId).ToList();
        var items = await GetMachineRowsAsync(from, to, machineIds, cancellationToken, processType,
            parameters.Summary, parameters.IncludeOpCycleTime);
        return new
        {
            generatedAt = timeProvider.GetUtcNow(),
            period = new { from, to },
            page = parameters.Page,
            pageSize = parameters.PageSize,
            total,
            totalPages,
            counts = new { all = allCount, current = allCount - movedCount, moved = movedCount, online = onlineCount, offline = offlineCount, idle = idleCount, maintenance = maintenanceCount, calculate = calculateCount, alarm = alarmCount },
            items
        };
    }

    public async Task<object> GetWorkOrdersAsync(
        WorkOrderDashboardQueryParameters parameters,
        CancellationToken cancellationToken)
    {
        await using var snapshot=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,cancellationToken);
        var processType = ProductionProcesses.Normalize(parameters.ProcessType);
        var search = parameters.Search?.Trim();
        // Scope at the database boundary. A WO may run at Balance and Insert at the
        // same time, while MachineState itself intentionally has no ProcessType.
        var scopedStates =
            from state in db.MachineStates.AsNoTracking()
            join machine in db.Machines.AsNoTracking() on state.MachineRefId equals machine.Id
            where machine.ProcessType == processType && state.CurrentWorkOrderRefId != null
            select new { State = state, Machine = machine };

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search}%";
            scopedStates = scopedStates.Where(item =>
                EF.Functions.ILike(item.State.CurrentWorkOrderRecord!.WorkOrderNumber, pattern) ||
                db.WorkOrders.Any(workOrder =>
                    workOrder.Id == item.State.CurrentWorkOrderRefId &&
                    EF.Functions.ILike(workOrder.Model, pattern)) ||
                EF.Functions.ILike(item.Machine.MachineId, pattern) ||
                EF.Functions.ILike(item.Machine.MachineName, pattern));
        }

        var query = scopedStates.Select(item => item.State.CurrentWorkOrderRecord!.WorkOrderNumber).Distinct();
        var total = await query.CountAsync(cancellationToken);
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)parameters.PageSize));
        var workOrderNumbers = await query.OrderBy(number => number)
            .Skip((parameters.Page - 1) * parameters.PageSize)
            .Take(parameters.PageSize)
            .ToListAsync(cancellationToken);

        var states = await scopedStates
            .Where(item => workOrderNumbers.Contains(item.State.CurrentWorkOrderRecord!.WorkOrderNumber))
            .Select(item => new
            {
                MachineId = item.Machine.MachineId,
                item.Machine.MachineName,
                CurrentWorkOrder = item.State.CurrentWorkOrderRecord!.WorkOrderNumber,
                item.State.Status,
                item.State.StatusMessage,
                item.State.ProgramVersion,
                item.State.LastHeartbeatAt
            })
            .ToListAsync(cancellationToken);
        var workOrders = await db.WorkOrders.AsNoTracking()
            .Where(workOrder => workOrderNumbers.Contains(workOrder.WorkOrderNumber))
            .ToDictionaryAsync(workOrder => workOrder.WorkOrderNumber, cancellationToken);
        var orderNumbers = workOrderNumbers.ToArray();
        var extensionRows = (await ProductionExtensionService.ReadAsync(db,orderNumbers,processType,cancellationToken))
            .Where(x=>x.ExtensionCount>0).ToLookup(x=>x.WorkOrder);
        var locks = await db.Database.SqlQuery<DeliveryLockInfo>($"""
            SELECT l.wo AS "Wo",l.hold_state AS "HoldState",l.locked_at AS "LockedAt",l.last_attempt_at AS "LastAttemptAt",
                l.next_retry_at AS "NextRetryAt",l.retry_count AS "RetryCount",l.last_response AS "LastResponse",
                count(*) FILTER (WHERE d.state=mes_delivery_state_code('SENT')) AS "Sent",
                count(*) FILTER (WHERE d.state NOT IN (mes_delivery_state_code('SENT'),mes_delivery_state_code('EXCLUDED_NG'))) AS "Outstanding"
            FROM active_mes_holds l JOIN mes_delivery d USING(wo,process)
            WHERE l.wo=ANY({orderNumbers}) AND d.state NOT IN (13,14,15,16) AND l.process={ProductionProcessValueConverter.ToCode(processType)}
            GROUP BY l.wo,l.process,l.hold_state,l.locked_at,l.last_attempt_at,l.next_retry_at,l.retry_count,l.last_response
            """).ToDictionaryAsync(x => x.Wo, cancellationToken);
        var actualByWorkOrder = await WorkOrderGroupQuery.LoadAsync(db, workOrderNumbers.ToArray(), processType, cancellationToken);
        var heartbeatCutoff = timeProvider.GetUtcNow() - MachineStatus.HeartbeatTimeout;

        var items = workOrderNumbers.Select(number =>
        {
            workOrders.TryGetValue(number, out var workOrder);
            actualByWorkOrder.TryGetValue(number, out var quantities);
            var assignedMachines = states.Where(state => state.CurrentWorkOrder == number)
                .OrderBy(state => state.MachineId)
                .Select(state =>
                {
                    return new
                    {
                        machineId = state.MachineId,
                        machineName = state.MachineName,
                        status = EffectiveStatus(state.Status, state.LastHeartbeatAt, heartbeatCutoff),
                        message = state.StatusMessage,
                        programVersion = state.ProgramVersion,
                        lastHeartbeatAt = state.LastHeartbeatAt
                    };
                }).ToList();
            return new
            {
                workOrder = number,
                model = workOrder?.Model,
                targetQty = workOrder?.TargetQty ?? 0,
                extensions = extensionRows[number].ToArray(),
                mesLock = locks.GetValueOrDefault(number),
                actualQty = quantities?.LocalActualQty ?? 0,
                groups = quantities?.Groups ?? [],
                historyReady = quantities?.HistoryReady ?? false,
                localActualQty = quantities?.LocalActualQty ?? 0,
                quantitySource = "LOCAL",
                machineCount = assignedMachines.Count,
                onlineCount = assignedMachines.Count(machine => machine.status == MachineStatus.Run),
                offlineCount = assignedMachines.Count(machine => machine.status == MachineStatus.Offline),
                idleCount = assignedMachines.Count(machine => machine.status == MachineStatus.Standby),
                maintenanceCount = assignedMachines.Count(machine => machine.status == MachineStatus.Maintenance),
                calculateCount = assignedMachines.Count(machine => machine.status == MachineStatus.Calculate),
                alarmCount = assignedMachines.Count(machine => machine.status == MachineStatus.Error),
                machines = assignedMachines
            };
        }).ToList();

        return new
        {
            generatedAt = timeProvider.GetUtcNow(),
            page = parameters.Page,
            pageSize = parameters.PageSize,
            total,
            totalPages,
            items
        };
    }

    public async Task<object> GetProductionOutputAsync(
        ProductionOutputParameters parameters,
        CancellationToken cancellationToken)
    {
        await using var snapshot=db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,cancellationToken):null;
        var (from, to) = ResolveRange(parameters);
        var bucket = parameters.Bucket.Trim().ToLowerInvariant();
        var query = db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == ProductionProcesses.Normalize(parameters.ProcessType) &&
                x.BucketStart >= from && x.BucketStart <= to);
        if (!string.IsNullOrWhiteSpace(parameters.MachineId))
        {
            var machineId = parameters.MachineId.Trim();
            query = query.Where(x => x.Machine.MachineId == machineId);
        }

        var hourly = await query.GroupBy(x => new
        {
            Year = x.BucketStart.AddHours(_plantOffset.TotalHours).Year,
            Month = x.BucketStart.AddHours(_plantOffset.TotalHours).Month,
            Day = x.BucketStart.AddHours(_plantOffset.TotalHours).Day,
            Hour = bucket == "hour" ? x.BucketStart.AddHours(_plantOffset.TotalHours).Hour : 0
        })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Pass = g.Sum(x => x.PassAttempts),
                Output = g.Sum(x => x.Output),
                Fail = g.Sum(x => x.FailAttempts)
                ,Ng = g.Sum(x => x.TestFailAttempts)
            }).ToListAsync(cancellationToken);
        var fromDate = from.ToOffset(_plantOffset).Date;
        var toDate = to.ToOffset(_plantOffset).Date;
        var archived = await db.ProductionDailySummaries.AsNoTracking()
            .Where(x => x.ProductionDate >= fromDate && x.ProductionDate <= toDate &&
                x.ProcessType == ProductionProcesses.Normalize(parameters.ProcessType) &&
                (string.IsNullOrWhiteSpace(parameters.MachineId) || x.Machine.MachineId == parameters.MachineId.Trim()))
            .GroupBy(x => new { x.ProductionDate.Year, x.ProductionDate.Month, x.ProductionDate.Day })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                Hour = 0,
                Pass = g.Sum(x => x.PassAttempts),
                Output = g.Sum(x => x.Output),
                Fail = g.Sum(x => x.FailAttempts)
                ,Ng = g.Sum(x => x.TestFailAttempts)
            }).ToListAsync(cancellationToken);
        var items = hourly.Concat(archived)
            .GroupBy(x => new { x.Year, x.Month, x.Day, Hour = bucket == "hour" ? x.Hour : 0 })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Pass = g.Sum(x => x.Pass),
                Output = g.Sum(x => x.Output),
                Fail = g.Sum(x => x.Fail)
                ,Ng = g.Sum(x => x.Ng)
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Day).ThenBy(x => x.Hour)
            .ToList();

        if (!string.IsNullOrWhiteSpace(parameters.MachineId))
        {
            var machineId = parameters.MachineId.Trim();
            var process = ProductionProcesses.Normalize(parameters.ProcessType);
            var counts = await db.OperatorHourlySummaries.AsNoTracking()
                .Where(x => x.Machine.MachineId == machineId && x.ProcessType == process &&
                    x.BucketStart >= from && x.BucketStart <= to)
                .GroupBy(x => new
                {
                    Year = x.BucketStart.AddHours(_plantOffset.TotalHours).Year,
                    Month = x.BucketStart.AddHours(_plantOffset.TotalHours).Month,
                    Day = x.BucketStart.AddHours(_plantOffset.TotalHours).Day,
                    Hour = bucket == "hour" ? x.BucketStart.AddHours(_plantOffset.TotalHours).Hour : 0
                })
                .Select(g => new
                {
                    g.Key,
                    Attempts = g.Sum(x => x.PassAttempts + x.MaterialFailAttempts + x.TestFailAttempts),
                    Count = g.Where(x => x.OperatorId != OperatorHourlySummaryService.UnassignedOperator)
                        .Select(x => x.OperatorId).Distinct().Count()
                }).ToListAsync(cancellationToken);
            var byBucket = counts.ToDictionary(x => x.Key);
            var machineItems = items.Select(x => new
            {
                x.Year, x.Month, x.Day, x.Hour, x.Pass, x.Output, x.Fail, x.Ng,
                OperatorCount = byBucket.TryGetValue(new { x.Year, x.Month, x.Day, x.Hour }, out var count) &&
                    count.Attempts == x.Pass + x.Fail + x.Ng ? (int?)count.Count : null
            });
            return new { generatedAt = timeProvider.GetUtcNow(), period = new { from, to }, bucket, items = machineItems };
        }

        return new { generatedAt = timeProvider.GetUtcNow(), period = new { from, to }, bucket, items };
    }

    private (DateTimeOffset From, DateTimeOffset To) ResolveRange(DashboardRangeParameters parameters)
    {
        var to = parameters.To ?? timeProvider.GetUtcNow();
        return (parameters.From ?? to.AddHours(-24), to);
    }

    private sealed class ParameterTrendSample
    {
        public DateTimeOffset ResultAt { get; init; }
        public decimal? Value { get; init; }
    }

    private sealed record MachineDashboardRow(
        string MachineId,
        string MachineName,
        string? DeviceName,
        string? MachineVersion,
        string Status,
        string? StatusMessage,
        string? CurrentWorkOrder,
        DateTimeOffset? LastHeartbeatAt,
        int Output,
        decimal? AverageCycleTimeSeconds,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        double? AverageOpCycleTimeSeconds,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        decimal? AverageRpm,
        string? Location,
        string CurrentProcessType,
        MachineWorkOrder? CurrentJob = null);

    private sealed record OverviewMachineRow(
        string MachineId,
        string MachineName,
        string Status,
        string? StatusMessage,
        DateTimeOffset? LastHeartbeatAt,
        string? CurrentWorkOrder);
}
