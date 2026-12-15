using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Validation;

namespace RotorMonitor.Api.Services;

public sealed class DashboardQueryService(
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

    public string? ValidateParameterTrend(ParameterTrendParameters parameters)
    {
        var error = ValidateRange(parameters);
        if (error is not null) return error;
        if (!TrendParameters.Contains(parameters.Parameter.Trim())) return "unsupported measurement parameter.";
        var bucket = parameters.Bucket.Trim().ToLowerInvariant();
        if (bucket is not ("hour" or "day")) return "bucket must be hour or day.";
        if (bucket == "hour" && parameters.From is { } from && parameters.To is { } to &&
            to - from > TimeSpan.FromDays(7))
            return "hour bucket range cannot exceed 7 days; use day bucket for longer periods.";
        return null;
    }

    public async Task<object> GetParameterTrendAsync(
        string machineId,
        ParameterTrendParameters parameters,
        CancellationToken cancellationToken)
    {
        var (from, to) = ResolveRange(parameters);
        var parameter = TrendParameters.Single(x => x.Equals(parameters.Parameter.Trim(), StringComparison.OrdinalIgnoreCase));
        var source = db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == ProductionProcesses.Normalize(parameters.ProcessType) && x.Disposition == "PRODUCTION" && x.Machine!.MachineId == machineId && x.ResultAt >= from && x.ResultAt <= to);
        IQueryable<ParameterTrendSample> samples = parameter switch
        {
            "P1_mass" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.P1Mass }),
            "P1_Phase" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.P1Phase }),
            "P2_mass" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.P2Mass }),
            "P2_Phase" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.P2Phase }),
            "ST_mass" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.StMass }),
            "ST_Phase" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.StPhase }),
            "RPM_Ref" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.RpmRef }),
            "RPM_Max" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.RpmMax }),
            "RPM_Min" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.RpmMin }),
            "Gav" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.Gav }),
            "Ang" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.Ang }),
            _ => throw new ArgumentOutOfRangeException(nameof(parameters))
        };
        samples = samples.Where(x => x.Value != null);
        var bucket = parameters.Bucket.Trim().ToLowerInvariant();
        var circular = parameter is "Ang" or "P1_Phase" or "P2_Phase" or "ST_Phase";
        const double radians = Math.PI / 180;
        var aggregates = await samples.GroupBy(x => new
        {
            Year = x.ResultAt.AddHours(_plantOffset.TotalHours).Year,
            Month = x.ResultAt.AddHours(_plantOffset.TotalHours).Month,
            Day = x.ResultAt.AddHours(_plantOffset.TotalHours).Day,
            Hour = bucket == "hour" ? x.ResultAt.AddHours(_plantOffset.TotalHours).Hour : 0
        })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Average = circular ? null : g.Average(x => x.Value),
                Sin = circular ? g.Average(x => Math.Sin((double)(x.Value!.Value % 360m) * radians)) : 0d,
                Cos = circular ? g.Average(x => Math.Cos((double)(x.Value!.Value % 360m) * radians)) : 0d,
                Minimum = g.Min(x => x.Value),
                Maximum = g.Max(x => x.Value),
                Samples = g.Count()
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Day).ThenBy(x => x.Hour)
            .ToListAsync(cancellationToken);
        var items = aggregates.Select(row => new
        {
            row.Year, row.Month, row.Day, row.Hour,
            Average = circular ? CircularMean(row.Sin, row.Cos) : row.Average,
            row.Minimum, row.Maximum, row.Samples
        }).ToArray();
        return new { parameter, bucket, circular, period = new { from, to }, items };
    }

    private static decimal? CircularMean(double sin, double cos)
    {
        // Opposing directions can cancel to within floating-point noise.
        if (sin * sin + cos * cos < 1e-24) return null;
        var degrees = Math.Atan2(sin, cos) * 180 / Math.PI;
        return Math.Round((decimal)degrees + 360m, 6) % 360m;
    }

    public async Task<object> GetOverviewAsync(CancellationToken cancellationToken, int days = 1,
        string? requestedProcessType = null, DateOnly? date = null)
    {
        var processType = ProductionProcesses.Normalize(requestedProcessType);
        if(days is not (1 or 7 or 30) || !ProductionProcesses.All.Contains(processType))
            throw new ArgumentException("Unsupported overview process or period.");
        if (date is { } selectedDate)
        {
            var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().ToOffset(_plantOffset).Date);
            if (selectedDate > today || selectedDate < today.AddYears(-1))
                throw new ArgumentOutOfRangeException(nameof(date), "Select a date within the past year.");
            async Task<object> ReadDay(CancellationToken token)
            {
                await using var snapshot = await db.Database.BeginTransactionAsync(
                    System.Data.IsolationLevel.RepeatableRead, token);
                var payload = await ComputeOverviewAsync(token, 1, processType, selectedDate);
                await snapshot.CommitAsync(token);
                return payload;
            }
            return selectedDate < today && historicalCache is not null
                ? await historicalCache.GetAsync(("overview", processType, selectedDate), ReadDay, cancellationToken)
                : await ReadDay(cancellationToken);
        }
        await ResolvePendingPartTargetsAsync(db, [], cancellationToken);
        var cacheKey = $"dashboard-overview:{processType}:{days}";
        if (cache.TryGetValue(cacheKey, out object? cached) && cached is not null)
            return cached;

        var overviewLock = OverviewLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await overviewLock.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue(cacheKey, out cached) && cached is not null)
                return cached;

            // Hourly-to-daily archival commits atomically; every overview query must
            // observe the same database version to avoid double/missing totals.
            await using var snapshot = await db.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.RepeatableRead, cancellationToken);
            var overview = await ComputeOverviewAsync(cancellationToken, days, processType);
            await snapshot.CommitAsync(cancellationToken);
            cache.Set(cacheKey, overview, OverviewCacheDuration);
            return overview;
        }
        finally
        {
            overviewLock.Release();
        }
    }

    private async Task<object> ComputeOverviewAsync(CancellationToken cancellationToken, int days, string processType, DateOnly? date = null)
    {
        var now = timeProvider.GetUtcNow();
        var liveNow = now;
        var plantToday = date?.ToDateTime(TimeOnly.MinValue) ?? now.ToOffset(_plantOffset).Date;
        var from = new DateTimeOffset(plantToday, _plantOffset).ToUniversalTime().AddDays(1 - days);
        if (date.HasValue && from.AddDays(1) <= now)
            now = from.AddDays(1).AddTicks(-10);
        var fromPlantDate = from.ToOffset(_plantOffset).Date;
        var toPlantDate = now.ToOffset(_plantOffset).Date;
        var machines = await GetOverviewMachineRowsAsync(
            liveNow - MachineStatus.HeartbeatTimeout, processType, cancellationToken);
        var processMachineIds = await db.Machines.AsNoTracking()
            .Where(x => x.ProcessType == processType).Select(x => x.MachineId).ToListAsync(cancellationToken);
        var heartbeatCutoff = liveNow - MachineStatus.HeartbeatTimeout;
        var totalMachines = processMachineIds.Count;
        // Preserve the existing status definitions while calculating every live bucket
        // from one consistent database snapshot instead of five sequential queries.
        var liveStatusCounts = await db.MachineStates.AsNoTracking()
            .Where(x => processMachineIds.Contains(x.Machine.MachineId) && x.LastHeartbeatAt >= heartbeatCutoff)
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Online = group.Count(x => x.Status == MachineStatus.Run),
                Alarm = group.Count(x => x.Status == MachineStatus.Error),
                Maintenance = group.Count(x => x.Status == "MAINTENANCE"),
                Calculate = group.Count(x => x.Status == MachineStatus.Calculate),
                Idle = group.Count(x => x.Status == MachineStatus.Standby)
            }).SingleOrDefaultAsync(cancellationToken);
        var onlineMachines = liveStatusCounts?.Online ?? 0;
        var alarmMachines = liveStatusCounts?.Alarm ?? 0;
        var maintenanceMachines = liveStatusCounts?.Maintenance ?? 0;
        var calculateMachines = liveStatusCounts?.Calculate ?? 0;
        var idleMachines = liveStatusCounts?.Idle ?? 0;
        var machineStatus = new
        {
            total = totalMachines,
            online = onlineMachines,
            offline = Math.Max(0, totalMachines - onlineMachines - idleMachines - maintenanceMachines - calculateMachines - alarmMachines),
            idle = idleMachines,
            maintenance = maintenanceMachines,
            calculate = calculateMachines,
            alarm = alarmMachines
        };

        var runningWorkOrderWindowMinutes = Math.Max(1, timeOptions.Value.RunningWorkOrderInactivityMinutes);
        var runningCutoff = liveNow.AddMinutes(-runningWorkOrderWindowMinutes);
        var activeMachineRows = await db.MachineStates.AsNoTracking()
            .Where(x => x.Machine.ProcessType == processType && x.CurrentWorkOrderRefId != null &&
                x.LastProductionSentAt >= runningCutoff)
            .GroupBy(x => x.CurrentWorkOrderRefId!.Value)
            .Select(group => new
            {
                WorkOrderRefId = group.Key,
                MachineCount = group.Count(),
                LastProductionAt = group.Max(x => x.LastProductionSentAt)!.Value
            })
            .ToListAsync(cancellationToken);
        var activeWorkOrderIds = activeMachineRows.Select(x => x.WorkOrderRefId).ToList();
        var activeMachineCounts = activeMachineRows.ToDictionary(x => x.WorkOrderRefId);
        var activeWorkOrders = await (from process in db.WorkOrderProcessSummaries.AsNoTracking()
                                      join order in db.WorkOrders.AsNoTracking() on process.WorkOrderRefId equals order.Id
                                      where process.ProcessType == processType && activeWorkOrderIds.Contains(order.Id)
                                      select new
                                      {
                                          WorkOrderRefId = order.Id,
                                          workOrder = order.WorkOrderNumber,
                                          order.Model,
                                          order.TargetQty,
                                          ActualQty = process.CurrentPassQty,
                                          LocalActualQty = process.CurrentPassQty,
                                          progressPercent = order.TargetQty <= 0 ? 0 :
                                              Math.Min(100m, process.CurrentPassQty * 100m / order.TargetQty),
                                          process.LastResultAt
                                      })
            .ToListAsync(cancellationToken);
        var runningWorkOrders = activeWorkOrders
            .OrderByDescending(x => activeMachineCounts[x.WorkOrderRefId].LastProductionAt)
            .ThenBy(x => x.WorkOrderRefId)
            .Select(x => new
        {
            x.workOrder,
            x.Model,
            x.TargetQty,
            x.ActualQty,
            x.LocalActualQty,
            x.progressPercent,
            machineCount = activeMachineCounts[x.WorkOrderRefId].MachineCount,
            LastResultAt = activeMachineCounts[x.WorkOrderRefId].LastProductionAt
        }).ToList();

        var attemptMetrics = await db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.BucketStart >= from && x.BucketStart <= now)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Pass = g.Sum(x => x.PassAttempts),
                Fail = g.Sum(x => x.FailAttempts),
                Ng = g.Sum(x => x.TestFailAttempts),
                CycleTimeTotalSeconds = g.Sum(x => x.CycleTimeTotalSeconds),
                CycleTimeSamples = g.Sum(x => x.CycleTimeSamples)
            }).SingleOrDefaultAsync(cancellationToken);
        var archivedMetrics = await db.ProductionDailySummaries.AsNoTracking()
            .Where(x => x.ProductionDate >= fromPlantDate &&
                x.ProductionDate <= toPlantDate && x.ProcessType == processType)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Pass = g.Sum(x => x.PassAttempts),
                Fail = g.Sum(x => x.FailAttempts),
                Ng = g.Sum(x => x.TestFailAttempts),
                CycleTimeTotalSeconds = g.Sum(x => x.CycleTimeTotalSeconds),
                CycleTimeSamples = g.Sum(x => x.CycleTimeSamples)
            }).SingleOrDefaultAsync(cancellationToken);

        var output = await db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.BucketStart >= from && x.BucketStart <= now)
            .SumAsync(x => x.Output, cancellationToken);
        output += await db.ProductionDailySummaries.AsNoTracking()
            .Where(x => x.ProductionDate >= fromPlantDate &&
                x.ProductionDate <= toPlantDate && x.ProcessType == processType)
            .SumAsync(x => x.Output, cancellationToken);
        var rawProductionOutput = await db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.BucketStart >= from && x.BucketStart <= now)
            .GroupBy(x => new
            {
                Year = x.BucketStart.AddHours(_plantOffset.TotalHours).Year,
                Month = x.BucketStart.AddHours(_plantOffset.TotalHours).Month,
                Day = x.BucketStart.AddHours(_plantOffset.TotalHours).Day,
                Hour = days == 1 ? x.BucketStart.AddHours(_plantOffset.TotalHours).Hour : 0
            })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Pass = g.Sum(x => x.PassAttempts),
                Fail = g.Sum(x => x.FailAttempts)
                ,Ng = g.Sum(x => x.TestFailAttempts)
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Day).ThenBy(x => x.Hour)
            .ToListAsync(cancellationToken);
        var archivedProductionOutput = await db.ProductionDailySummaries.AsNoTracking()
            .Where(x => x.ProductionDate >= fromPlantDate &&
                x.ProductionDate <= toPlantDate && x.ProcessType == processType)
            .GroupBy(x => new
            {
                x.ProductionDate.Year,
                x.ProductionDate.Month,
                x.ProductionDate.Day
            })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                Hour = 0,
                Pass = g.Sum(x => x.PassAttempts),
                Fail = g.Sum(x => x.FailAttempts)
                ,Ng = g.Sum(x => x.TestFailAttempts)
            }).ToListAsync(cancellationToken);
        var hourlyChart = days == 1 && archivedProductionOutput.Count == 0;
        var productionOutput = rawProductionOutput.Concat(archivedProductionOutput)
            .GroupBy(x => new { x.Year, x.Month, x.Day, Hour = hourlyChart ? x.Hour : 0 })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Pass = g.Sum(x => x.Pass),
                Fail = g.Sum(x => x.Fail)
                ,Ng = g.Sum(x => x.Ng)
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Day).ThenBy(x => x.Hour)
            .ToList();

        var recentActivity = await db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.Disposition == "PRODUCTION" && x.ResultAt >= from && x.ResultAt <= now)
            .OrderByDescending(x => x.ResultAt)
            .ThenByDescending(x => x.Id)
            .Take(4)
            .Select(x => new
            {
                x.EventId,
                MachineId = x.Machine!.MachineId,
                MachineName = x.Machine!.MachineName,
                WorkOrder = x.WorkOrderRecord!.WorkOrderNumber,
                Model = db.WorkOrders.Where(workOrder => workOrder.WorkOrderNumber == x.WorkOrderRecord!.WorkOrderNumber)
                    .Select(workOrder => workOrder.Model).FirstOrDefault(),
                x.SerialNumber,
                x.Result,
                x.OperatorId,
                x.ResultAt,
                x.Shift
            }).ToListAsync(cancellationToken);

        var productionIssues = await db.ProductionIssues.AsNoTracking()
            .Where(x => x.ActiveKey != null && (x.ProcessType==processType || (x.ProcessType==null && processMachineIds.Contains(x.MachineId))))
            .OrderByDescending(x => x.LastSeenAt)
            .Take(5)
            .Select(x => new
            {
                x.Id,
                x.MachineId,
                x.WorkOrder,
                x.Category,
                x.Status,
                x.OccurrenceCount,
                x.ReopenedCount,
                x.FirstSeenAt,
                x.LastSeenAt,
                x.LastEventId,
                x.LastSerialNumber,
                x.LastFailureCode,
                x.LastFailureMessage,
                x.AcknowledgedAt,
                x.AcknowledgedBy,
                x.CorrectionWorkOrder,
                x.VerificationStartedAt
            }).ToListAsync(cancellationToken);
        var productionIssueCount = await db.ProductionIssues.AsNoTracking()
            .CountAsync(x => x.ActiveKey != null && (x.ProcessType==processType || (x.ProcessType==null && processMachineIds.Contains(x.MachineId))), cancellationToken);

        var pass = (attemptMetrics?.Pass ?? 0) + (archivedMetrics?.Pass ?? 0);
        var fail = (attemptMetrics?.Fail ?? 0) + (archivedMetrics?.Fail ?? 0);
        var ng = (attemptMetrics?.Ng ?? 0) + (archivedMetrics?.Ng ?? 0);
        var cycleSamples = archivedMetrics?.CycleTimeSamples ?? 0;
        var rawCycleSamples = attemptMetrics?.CycleTimeSamples ?? 0;
        var rawCycleTotal = attemptMetrics?.CycleTimeTotalSeconds ?? 0;
        // Rank every machine with production in this process, including computers
        // now assigned elsewhere. Do not rank the five recent live-machine cards.
        var outputSources = db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.BucketStart >= from && x.BucketStart <= now)
            .Select(x => new { MachineId = x.Machine.MachineId, x.Output })
            .Concat(db.ProductionDailySummaries.AsNoTracking()
                .Where(x => x.ProcessType == processType && x.ProductionDate >= fromPlantDate && x.ProductionDate <= toPlantDate)
                .Select(x => new { MachineId = x.Machine.MachineId, x.Output }));
        var topMachineOutputs = await outputSources.GroupBy(x => x.MachineId)
            .Select(g => new { MachineId = g.Key, Output = g.Sum(x => x.Output) })
            .Where(x => x.Output > 0)
            .OrderByDescending(x => x.Output).ThenBy(x => x.MachineId)
            .Take(8).ToListAsync(cancellationToken);
        var topIds = topMachineOutputs.Select(x => x.MachineId).ToArray();
        var topNames = await db.Machines.AsNoTracking().Where(x => topIds.Contains(x.MachineId))
            .ToDictionaryAsync(x => x.MachineId, x => x.MachineName, cancellationToken);
        var topOutputMachines = topMachineOutputs.Select(x => new
        {
            x.MachineId,
            machineName = topNames.GetValueOrDefault(x.MachineId) ?? x.MachineId,
            x.Output
        }).ToList();
        return new
        {
            period = new { days, date, from, to = now, bucket = hourlyChart ? "hour" : "day",
                hasArchivedProduction = archivedProductionOutput.Count > 0 },
            production = new
            {
                output,
                passAttempts = pass,
                failAttempts = fail,
                testFailAttempts = ng,
                yieldPercent = pass + fail + ng == 0 ? 0 : pass * 100m / (pass + fail + ng),
                averageCycleTimeSeconds = rawCycleSamples + cycleSamples == 0 ? (decimal?)null :
                    (rawCycleTotal + (archivedMetrics?.CycleTimeTotalSeconds ?? 0)) /
                    (rawCycleSamples + cycleSamples)
            },
            machines,
            topOutputMachines,
            machineStatus,
            runningWorkOrders,
            runningWorkOrderWindowMinutes,
            productionIssues,
            productionIssueCount,
            productionOutput,
            recentActivity
        };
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

    public async Task<object?> GetMachineSummaryAsync(
        string machineId,
        DashboardRangeParameters parameters,
        CancellationToken cancellationToken)
    {
        await using var snapshot = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken) : null;
        var machine = await db.Machines.AsNoTracking()
            .SingleOrDefaultAsync(x => x.MachineId == machineId, cancellationToken);
        if (machine is null) return null;
        var state = await db.MachineStates.AsNoTracking().Include(x => x.CurrentWorkOrderRecord)
            .SingleOrDefaultAsync(x => x.MachineRefId == machine.Id, cancellationToken);
        var processType = parameters.ProcessType is null ? machine.ProcessType : ProductionProcesses.Normalize(parameters.ProcessType);
        var profile = await db.MachineProcessStates.AsNoTracking()
            .Include(x => x.CurrentWorkOrderRecord)
            .SingleOrDefaultAsync(
                x => x.MachineRefId == machine.Id && x.ProcessType == processType, cancellationToken);
        var hasCurrentProduction = processType == machine.ProcessType && state?.CurrentWorkOrderRefId is not null;
        var currentWorkOrder = hasCurrentProduction
            ? state!.CurrentWorkOrderRecord?.WorkOrderNumber
            : profile?.CurrentWorkOrderRecord?.WorkOrderNumber;
        var currentCycleTimes = await CurrentWorkOrderCycleTime.ReadAsync(db,
            new Dictionary<string,string?> { [machineId] = currentWorkOrder }, processType, cancellationToken);
        var (from, to) = ResolveRange(parameters);
        MachinePeriodMetric? attempts;
        int output;
        if(parameters.Summary && MachinePeriodMetrics.CanUse(from,to,timeProvider.GetUtcNow(),_plantOffset)) {
            var metrics=await MachinePeriodMetrics.ReadAsync(db,[machineId],processType,from,to,_plantOffset,cancellationToken);
            metrics.TryGetValue(machineId,out attempts);
            output=attempts?.Output??0;
        } else {
        attempts = await db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.Disposition == "PRODUCTION" &&
                x.Machine!.MachineId == machineId && x.ResultAt >= from && x.ResultAt <= to)
            .GroupBy(_ => 1)
            .Select(g => new MachinePeriodMetric
            {
                Total = g.Count(),
                Pass = g.Count(x => x.Result == "PASS"),
                Fail = g.Count(x => x.Result == "FAIL"),
                Ng = g.Count(x => x.Result == "NG"),
                AverageCycleTimeSeconds = g.Average(x => x.CycleTimeSeconds),
                AverageRpm = g.Average(x => x.BalanceDetails!.RpmRef),
                LastResultAt = g.Max(x => x.ResultAt)
            }).SingleOrDefaultAsync(cancellationToken);
        output = await db.SerialLatestResults.AsNoTracking()
            .CountAsync(x => x.ProcessType == processType && x.ProductionResultEvent.Machine!.MachineId == machineId && x.ProductionResultEvent.Result == "PASS" &&
                x.ProductionResultEvent.ResultAt >= from && x.ProductionResultEvent.ResultAt <= to, cancellationToken);
        }
        var latestResult = currentWorkOrder is null ? null :
            await db.ProductionResultEvents.AsNoTracking()
                .Where(x => x.ProcessType == processType && x.Disposition == "PRODUCTION" && x.Machine!.MachineId == machineId && x.WorkOrderRecord!.WorkOrderNumber == currentWorkOrder)
                .OrderByDescending(x => x.ResultAt).ThenByDescending(x => x.Id)
                .Select(x => new { x.PartNo, x.PartName, x.SerialNumber, x.ResultAt })
                .FirstOrDefaultAsync(cancellationToken);
        var workOrderEntity = currentWorkOrder is null ? null :
            await db.WorkOrders.AsNoTracking().SingleOrDefaultAsync(
                x => x.WorkOrderNumber == currentWorkOrder, cancellationToken);
        var processSummary = currentWorkOrder is null ? null :
            await db.WorkOrderProcessSummaries.Include(x => x.WorkOrderRecord).AsNoTracking()
                .Where(x => x.WorkOrderRecord!.WorkOrderNumber == currentWorkOrder && x.ProcessType == processType)
                .OrderByDescending(x => x.LastResultAt)
                .FirstOrDefaultAsync(cancellationToken);
        var localActualQty = processSummary?.CurrentPassQty ?? 0;
        var actualQty = localActualQty;
        int? partActualQty = null;
        int? partTargetQty = null;
        string? partTargetError = null;
        if (workOrderEntity != null && latestResult?.PartNo is { Length: > 0 } partNo)
        {
            partActualQty = await PartTargetProgress.CountPassAsync(db, workOrderEntity.Id, processType,
                PartTargetProgress.Normalize(partNo), cancellationToken);
            var targets = await LoadCardTargetsAsync([(workOrderEntity.WorkOrderNumber, partNo)], cancellationToken);
            if (targets.Values.TryGetValue((workOrderEntity.WorkOrderNumber, partNo.Trim().ToUpperInvariant()), out var target))
                partTargetQty = target;
            partTargetError = targets.Errors.GetValueOrDefault(workOrderEntity.WorkOrderNumber);
        }
        var workOrder = workOrderEntity is null ? null : new
        {
            workOrder = workOrderEntity.WorkOrderNumber,
            workOrderEntity.Model,
            partNo = latestResult?.PartNo,
            partName = latestResult?.PartName,
            latestSerialNumber = latestResult?.SerialNumber,
            latestResultAt = latestResult?.ResultAt,
            averageCycleTimeSeconds = currentCycleTimes.GetValueOrDefault(machineId),
            workOrderEntity.TargetQty,
            actualQty,
            localActualQty,
            partActualQty,
            partTargetQty,
            partTargetError,
            remainingQty = Math.Max(workOrderEntity.TargetQty - actualQty, 0),
            progressPercent = workOrderEntity.TargetQty == 0 ? 0 : actualQty * 100m / workOrderEntity.TargetQty,
            status = processSummary?.Status ?? workOrderEntity.Status
        };
        var pass = attempts?.Pass ?? 0;
        var fail = attempts?.Fail ?? 0;
        var ng = attempts?.Ng ?? 0;
        var offlineBefore = timeProvider.GetUtcNow() - MachineStatus.HeartbeatTimeout;
        return new
        {
            generatedAt = timeProvider.GetUtcNow(),
            period = new { from, to },
            machine = new
            {
                machine.MachineId,
                machine.MachineName,
                machine.DeviceName,
                machine.MachineVersion,
                processType,
                currentProcessType = machine.ProcessType,
                hasCurrentProduction,
                machine.ProcessChangedAt,
                groupName = profile?.GroupName,
                lineName = profile?.LineName,
                stationName = profile?.StationName,
                machine.MacAddress,
                machine.Location,
                status = EffectiveStatus(state?.Status, state?.LastHeartbeatAt, offlineBefore),
                statusMessage = state?.StatusMessage,
                currentWorkOrder,
                programVersion = hasCurrentProduction ? state!.ProgramVersion : profile?.ProgramVersion,
                currentOperatorId = hasCurrentProduction ? state!.CurrentOperatorId : profile?.CurrentOperatorId,
                state?.LastHeartbeatAt,
                machine.LastSeenAt
            },
            production = new
            {
                output,
                totalAttempts = attempts?.Total ?? 0,
                passAttempts = pass,
                failAttempts = fail,
                testFailAttempts = ng,
                yieldPercent = pass + fail + ng == 0 ? 0 : pass * 100m / (pass + fail + ng),
                attempts?.AverageCycleTimeSeconds,
                attempts?.AverageRpm,
                attempts?.LastResultAt
            },
            workOrder
        };
    }

    public async Task<object?> GetMachineDashboardAsync(
        string machineId,
        DashboardRangeParameters parameters,
        CancellationToken cancellationToken)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        var summary = await GetMachineSummaryAsync(machineId, parameters, cancellationToken);
        if (summary is null) return null;

        var bucket = parameters.From is { } from && parameters.To is { } to &&
                     to - from > TimeSpan.FromDays(1)
            ? "day"
            : "hour";
        var processType = parameters.ProcessType is null
            ? await db.Machines.AsNoTracking().Where(x => x.MachineId == machineId).Select(x => x.ProcessType).SingleAsync(cancellationToken)
            : ProductionProcesses.Normalize(parameters.ProcessType);
        var productionOutput = await GetProductionOutputAsync(new ProductionOutputParameters
        {
            MachineId = machineId,
            ProcessType = processType,
            From = parameters.From,
            To = parameters.To,
            Bucket = bucket
        }, cancellationToken);

        return new { summary, productionOutput };
    }

    private async Task<List<OverviewMachineRow>> GetOverviewMachineRowsAsync(
        DateTimeOffset offlineBefore,
        string processType,
        CancellationToken cancellationToken)
    {
        var machines = await (from machine in db.Machines.AsNoTracking()
                              join state in db.MachineStates.AsNoTracking() on machine.Id equals state.MachineRefId
                              where machine.ProcessType == processType
                              orderby state.LastHeartbeatAt descending, machine.MachineId
                              select new { machine.MachineId, machine.MachineName })
            .Take(5)
            .ToListAsync(cancellationToken);
        var machineIds = machines.Select(x => x.MachineId).ToList();
        var states = await db.MachineStates.AsNoTracking()
            .Where(x => machineIds.Contains(x.Machine.MachineId))
            .Select(x => new
            {
                MachineId = x.Machine.MachineId,
                x.Status,
                x.StatusMessage,
                CurrentWorkOrder = x.CurrentWorkOrderRecord == null ? null : x.CurrentWorkOrderRecord.WorkOrderNumber,
                x.LastHeartbeatAt
            }).ToDictionaryAsync(x => x.MachineId, cancellationToken);
        var requestedOrder = machineIds.Select((machineId, index) => new { machineId, index })
            .ToDictionary(x => x.machineId, x => x.index, StringComparer.OrdinalIgnoreCase);
        return machines.Select(machine =>
        {
            states.TryGetValue(machine.MachineId, out var state);
            return new OverviewMachineRow(machine.MachineId, machine.MachineName,
                EffectiveStatus(state?.Status, state?.LastHeartbeatAt, offlineBefore),
                state?.StatusMessage, state?.LastHeartbeatAt, state?.CurrentWorkOrder);
        }).OrderBy(machine => requestedOrder.GetValueOrDefault(machine.MachineId, int.MaxValue)).ToList();
    }

    private static string EffectiveStatus(
        string? status,
        DateTimeOffset? lastHeartbeatAt,
        DateTimeOffset offlineBefore) =>
        lastHeartbeatAt is null || lastHeartbeatAt < offlineBefore
            ? MachineStatus.Offline
            : MachineStatus.NormalizeOrStandby(status);

    private async Task<List<MachineDashboardRow>> GetMachineRowsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        IReadOnlyCollection<string> machineIds,
        CancellationToken cancellationToken,
        string processType, bool summary, bool includeOpCycleTime)
    {
        var requestedOrder = machineIds.Select((machineId, index) => new { machineId, index })
            .ToDictionary(x => x.machineId, x => x.index, StringComparer.OrdinalIgnoreCase);
        var machines = await db.Machines.AsNoTracking().Where(x => machineIds.Contains(x.MachineId)).OrderBy(x => x.MachineId)
            .Select(x => new { x.Id, x.MachineId, x.MachineName, x.DeviceName, x.MachineVersion, x.Location, x.ProcessType })
            .ToListAsync(cancellationToken);
        var states = await db.MachineStates.AsNoTracking()
            .Where(x => machineIds.Contains(x.Machine.MachineId))
            .Select(x => new { MachineId = x.Machine.MachineId, x.Status, x.StatusMessage, x.LastHeartbeatAt })
            .ToDictionaryAsync(x => x.MachineId, cancellationToken);
        var profiles = await (from profile in db.MachineProcessStates.AsNoTracking()
            join machine in db.Machines.AsNoTracking() on profile.MachineRefId equals machine.Id
            join order in db.WorkOrders.AsNoTracking() on profile.CurrentWorkOrderRefId equals order.Id into orders
            from order in orders.DefaultIfEmpty()
            where machineIds.Contains(machine.MachineId) && profile.ProcessType == processType
            select new { machine.MachineId,
                CurrentWorkOrder = order == null ? null : order.WorkOrderNumber,
                Model = order == null ? null : order.Model })
            .ToDictionaryAsync(x => x.MachineId, cancellationToken);
        var currentOrders = profiles.Values.Select(x => x.CurrentWorkOrder).Where(x => x != null).Distinct().ToArray();
        var currentCycleTimes = await CurrentWorkOrderCycleTime.ReadAsync(db,
            machines.ToDictionary(x => x.MachineId, x => x.ProcessType == processType
                ? profiles.GetValueOrDefault(x.MachineId)?.CurrentWorkOrder : null), processType, cancellationToken);
        var opCycleTimes = new Dictionary<long, double?>();
        if (includeOpCycleTime)
        {
            var assignments = machines
                .Where(x => x.ProcessType == processType && profiles.GetValueOrDefault(x.MachineId)?.CurrentWorkOrder is not null)
                .ToDictionary(x => x.MachineId, x => profiles[x.MachineId].CurrentWorkOrder!);
            var measurements = await OperatorCycleTimes.ReadWorkOrdersAsync(db, assignments, processType, cancellationToken);
            opCycleTimes = measurements.ToDictionary(x => x.MachineRefId, x => x.ActiveSeconds);
        }
        var latestProducts = await db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.Disposition == "PRODUCTION" &&
                machineIds.Contains(x.Machine!.MachineId) &&
                currentOrders.Contains(x.WorkOrderRecord!.WorkOrderNumber))
            .GroupBy(x => new { MachineId = x.Machine!.MachineId, WorkOrder = x.WorkOrderRecord!.WorkOrderNumber })
            .Select(group => new
            {
                group.Key.MachineId,
                group.Key.WorkOrder,
                Product = group.OrderByDescending(x => x.ResultAt).ThenByDescending(x => x.Id)
                    .Select(x => new { x.PartNo, x.PartName, x.LineName }).FirstOrDefault()
            })
            .ToDictionaryAsync(x => $"{x.MachineId}\u001f{x.WorkOrder}", x => x.Product, cancellationToken);
        var partNumbers = latestProducts.Values.Select(x => x?.PartNo).OfType<string>()
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(PartTargetProgress.Normalize).Distinct().ToArray();
        var partTargets = await LoadCardTargetsAsync(latestProducts.Where(x => !string.IsNullOrWhiteSpace(x.Value?.PartNo))
            .Select(x => (x.Key[(x.Key.IndexOf('\u001f') + 1)..], x.Value!.PartNo!)).ToArray(), cancellationToken);
        var partTotals = await db.SerialLatestResults.AsNoTracking()
            .Where(x => x.ProcessType == processType &&
                currentOrders.Contains(x.ProductionResultEvent.WorkOrderRecord!.WorkOrderNumber) &&
                x.ProductionResultEvent.PartNo != null && partNumbers.Contains(x.ProductionResultEvent.PartNo.Trim().ToUpper()) &&
                x.ProductionResultEvent.Result == "PASS" && x.ProductionResultEvent.Disposition == "PRODUCTION")
            .GroupBy(x => new { Wo = x.ProductionResultEvent.WorkOrderRecord!.WorkOrderNumber, PartNo = x.ProductionResultEvent.PartNo!.Trim().ToUpper() })
            .Select(x => new { x.Key.Wo, x.Key.PartNo, Count = x.Select(row => row.SerialNumber).Distinct().Count() })
            .ToDictionaryAsync(x => (x.Wo, x.PartNo), x => x.Count, cancellationToken);

        var latestKnownPartNames = await db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.Disposition == "PRODUCTION" &&
                machineIds.Contains(x.Machine!.MachineId) &&
                currentOrders.Contains(x.WorkOrderRecord!.WorkOrderNumber) &&
                x.PartNo != null && x.PartNo != "" && x.PartName != null && x.PartName != "")
            .GroupBy(x => new
            {
                MachineId = x.Machine!.MachineId,
                WorkOrder = x.WorkOrderRecord!.WorkOrderNumber,
                x.PartNo
            })
            .Select(group => new
            {
                group.Key.MachineId,
                group.Key.WorkOrder,
                group.Key.PartNo,
                PartName = group.OrderByDescending(x => x.ResultAt).ThenByDescending(x => x.Id)
                    .Select(x => x.PartName).FirstOrDefault()
            })
            .ToDictionaryAsync(x => $"{x.MachineId}\u001f{x.WorkOrder}\u001f{x.PartNo}",
                x => x.PartName, cancellationToken);
        Dictionary<string,MachinePeriodMetric> metrics;
        Dictionary<string,int> outputs;
        if(summary && MachinePeriodMetrics.CanUse(from,to,timeProvider.GetUtcNow(),_plantOffset)) {
            metrics=await MachinePeriodMetrics.ReadCardsAsync(db,machineIds.ToArray(),processType,from,to,_plantOffset,cancellationToken);
            outputs=metrics.ToDictionary(item=>item.Key,item=>item.Value.Output);
        } else {
        metrics = await db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.Disposition == "PRODUCTION" && machineIds.Contains(x.Machine!.MachineId) && x.ResultAt >= from && x.ResultAt <= to)
            .GroupBy(x => x.Machine!.MachineId)
            .Select(g => new MachinePeriodMetric
            {
                MachineId = g.Key,
                AverageCycleTimeSeconds = g.Average(x => x.CycleTimeSeconds),
                AverageRpm = processType == ProductionProcesses.ActiveBalance ? null : g.Average(x => x.BalanceDetails!.RpmRef)
            }).ToDictionaryAsync(x => x.MachineId, cancellationToken);
        outputs = await db.SerialLatestResults.AsNoTracking()
            .Where(x => x.ProcessType == processType && machineIds.Contains(x.ProductionResultEvent.Machine!.MachineId) && x.ProductionResultEvent.Result == "PASS" && x.ProductionResultEvent.ResultAt >= from && x.ProductionResultEvent.ResultAt <= to)
            .GroupBy(x => x.ProductionResultEvent.Machine!.MachineId)
            .Select(g => new { MachineId = g.Key, Output = g.Count() })
            .ToDictionaryAsync(x => x.MachineId, x => x.Output, cancellationToken);
        }

        return machines.Select(machine =>
        {
            states.TryGetValue(machine.MachineId, out var state);
            profiles.TryGetValue(machine.MachineId, out var profile);
            metrics.TryGetValue(machine.MachineId, out var metric);
            outputs.TryGetValue(machine.MachineId, out var output);
            var currentWorkOrder = profile?.CurrentWorkOrder;
            var latestProduct = currentWorkOrder is null ? null
                : latestProducts.GetValueOrDefault($"{machine.MachineId}\u001f{currentWorkOrder}");
            var partName = latestProduct?.PartName;
            if (string.IsNullOrWhiteSpace(partName) && currentWorkOrder is not null &&
                !string.IsNullOrWhiteSpace(latestProduct?.PartNo))
                partName = latestKnownPartNames.GetValueOrDefault(
                    $"{machine.MachineId}\u001f{currentWorkOrder}\u001f{latestProduct.PartNo}");
            return new MachineDashboardRow(
                machine.MachineId,
                machine.MachineName,
                machine.DeviceName,
                machine.MachineVersion,
                machine.ProcessType == processType ? MachineStatus.NormalizeOrStandby(state?.Status) : "MOVED",
                state?.StatusMessage,
                profile?.CurrentWorkOrder,
                state?.LastHeartbeatAt,
                output,
                currentCycleTimes.GetValueOrDefault(machine.MachineId),
                opCycleTimes.GetValueOrDefault(machine.Id),
                metric?.AverageRpm,
                machine.Location,
                machine.ProcessType,
                profile?.CurrentWorkOrder is string wo && machine.ProcessType == processType
                    ? new MachineWorkOrder(wo, profile.Model, latestProduct?.PartNo, partName,
                        latestProduct?.PartNo is { Length: > 0 } part ? partTotals.GetValueOrDefault((wo, PartTargetProgress.Normalize(part))) : null,
                        latestProduct?.PartNo is { Length: > 0 } targetPart &&
                            partTargets.Values.TryGetValue((wo, targetPart.Trim().ToUpperInvariant()), out var target) ? target : null,
                        partTargets.Errors.GetValueOrDefault(wo)) : null);
        }).OrderBy(machine => requestedOrder.GetValueOrDefault(machine.MachineId, int.MaxValue)).ToList();
    }

    private sealed class NaturalMachineNameComparer : IComparer<string>
    {
        public static readonly NaturalMachineNameComparer Instance = new();

        public int Compare(string? left, string? right)
        {
            left ??= "";
            right ??= "";
            var categoryComparison = NameCategory(left).CompareTo(NameCategory(right));
            if (categoryComparison != 0) return categoryComparison;
            var leftIndex = 0;
            var rightIndex = 0;
            while (leftIndex < left.Length && rightIndex < right.Length)
            {
                if (char.IsDigit(left[leftIndex]) && char.IsDigit(right[rightIndex]))
                {
                    var leftEnd = leftIndex;
                    var rightEnd = rightIndex;
                    while (leftEnd < left.Length && char.IsDigit(left[leftEnd])) leftEnd++;
                    while (rightEnd < right.Length && char.IsDigit(right[rightEnd])) rightEnd++;
                    var leftSignificant = leftIndex;
                    var rightSignificant = rightIndex;
                    while (leftSignificant < leftEnd - 1 && left[leftSignificant] == '0') leftSignificant++;
                    while (rightSignificant < rightEnd - 1 && right[rightSignificant] == '0') rightSignificant++;
                    var lengthComparison = (leftEnd - leftSignificant).CompareTo(rightEnd - rightSignificant);
                    if (lengthComparison != 0) return lengthComparison;
                    for (var index = 0; index < leftEnd - leftSignificant; index++)
                    {
                        var digitComparison = left[leftSignificant + index].CompareTo(right[rightSignificant + index]);
                        if (digitComparison != 0) return digitComparison;
                    }
                    leftIndex = leftEnd;
                    rightIndex = rightEnd;
                    continue;
                }

                var characterComparison = char.ToUpperInvariant(left[leftIndex])
                    .CompareTo(char.ToUpperInvariant(right[rightIndex]));
                if (characterComparison != 0) return characterComparison;
                leftIndex++;
                rightIndex++;
            }
            return left.Length.CompareTo(right.Length);
        }

        private static int NameCategory(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return 2;
            return char.IsLetter(value.TrimStart()[0]) ? 0 : 1;
        }
    }

    private sealed record TargetRow(long Id, string Wo, string Part, int? Qty, string? Error);
    private sealed record TargetOrder(long Id, string Wo);

    private async Task<(Dictionary<(string, string), int> Values, Dictionary<string, string> Errors)> LoadCardTargetsAsync(
        (string Wo, string Part)[] keys, CancellationToken token)
    {
        if (keys.Length == 0) return (new(), new());
        var normalized = keys.Select(x => (x.Wo, Part: PartTargetProgress.Normalize(x.Part))).Distinct().ToArray();
        var orders = normalized.Select(x => x.Wo).Distinct().ToArray();
        var parts = normalized.Select(x => x.Part).Distinct().ToArray();
        // Read and resolve targets outside the dashboard's repeatable-read snapshot.
        using var scope = db.Database.CurrentTransaction == null ? null : scopes?.CreateScope();
        var targetDb = scope?.ServiceProvider.GetRequiredService<RotorMonitorDbContext>() ?? db;
        if (targetDb.Database.CurrentTransaction == null)
        {
            // Existing cards may show results received before targets were tracked.
            foreach (var key in normalized)
                await targetDb.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO work_order_part_targets(work_order_id,part_no,first_result_at)
                    SELECT "Id",{key.Part},now() FROM work_orders WHERE "WorkOrderNumber"={key.Wo}
                    ON CONFLICT DO NOTHING
                    """, token);
            await ResolvePendingPartTargetsAsync(targetDb, orders, token);
        }
        var rows = await targetDb.Database.SqlQuery<TargetRow>($"""
            SELECT w."Id" AS "Id",w."WorkOrderNumber" AS "Wo",p.part_no AS "Part",
                p.plan_qty AS "Qty",p.last_lookup_error AS "Error"
            FROM work_order_part_targets p JOIN work_orders w ON w."Id"=p.work_order_id
            WHERE w."WorkOrderNumber"=ANY({orders}) AND p.part_no=ANY({parts})
            """).ToArrayAsync(token);
        return (rows.Where(x => x.Qty.HasValue).ToDictionary(x => (x.Wo, x.Part), x => x.Qty!.Value),
            rows.Where(x => x.Error != null).GroupBy(x => x.Wo).ToDictionary(x => x.Key, x => x.First().Error!));
    }

    private async Task ResolvePendingPartTargetsAsync(RotorMonitorDbContext targetDb, string[] orders, CancellationToken token)
    {
        var context = httpContext?.HttpContext;
        if (clients == null || context?.User.Identity?.IsAuthenticated != true ||
            !System.Net.Http.Headers.AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var authorization) ||
            !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(authorization.Parameter)) return;
        var due = await targetDb.Database.SqlQuery<TargetOrder>($"""
            SELECT w."Id" AS "Id",w."WorkOrderNumber" AS "Wo"
            FROM work_orders w JOIN work_order_part_targets p ON p.work_order_id=w."Id"
            WHERE p.lookup_status={(short)PartTargetLookupStatus.Pending} AND (p.next_retry_at IS NULL OR p.next_retry_at <= now())
                AND (cardinality({orders})=0 OR w."WorkOrderNumber"=ANY({orders}))
            GROUP BY w."Id",w."WorkOrderNumber" ORDER BY min(p.first_result_at) LIMIT 8
            """).ToArrayAsync(token);
        if (due.Length == 0) return;
        using var client = clients.CreateClient("MesData");
        foreach (var order in due)
        {
            // Claim due rows before the HTTP call so concurrent dashboard requests do not repeat it.
            var claimed = await targetDb.Database.SqlQuery<string>($"""
                UPDATE work_order_part_targets SET next_retry_at=now()+interval '1 minute'
                WHERE work_order_id={order.Id} AND lookup_status={(short)PartTargetLookupStatus.Pending}
                  AND (next_retry_at IS NULL OR next_retry_at<=now()) RETURNING part_no AS "Value"
                """).ToListAsync(token);
            if (claimed.Count == 0) continue;
            var values = new Dictionary<string, int>();
            string? error = null;
            var catalogComplete = false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"workorder/{Uri.EscapeDataString(order.Wo)}/detail");
                request.Headers.Authorization = authorization;
                using var response = await client.SendAsync(request, timeout.Token);
                if (!response.IsSuccessStatusCode) error = $"WO detail: HTTP {(int)response.StatusCode}";
                else
                {
                    using var doc = await System.Text.Json.JsonDocument.ParseAsync(
                        await response.Content.ReadAsStreamAsync(timeout.Token), cancellationToken: timeout.Token);
                    var root = doc.RootElement;
                    if (root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("data", out var data)) root = data;
                    if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("items", out var items) ||
                        items.ValueKind != System.Text.Json.JsonValueKind.Array) error = "WO detail response has no items array";
                    else
                    {
                        var groups = items.EnumerateArray().Where(x => x.ValueKind == System.Text.Json.JsonValueKind.Object &&
                            x.TryGetProperty("partNo", out var number) && number.ValueKind == System.Text.Json.JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(number.GetString()))
                            .GroupBy(x => PartTargetProgress.Normalize(x.GetProperty("partNo").GetString()!)).ToArray();
                        foreach (var group in groups)
                        {
                            var plans = group.Select(x => x.TryGetProperty("planQty", out var value) &&
                                TryReadPlanQty(value, out var qty) ? qty : -1).Distinct().ToArray();
                            if (plans.Length == 1 && plans[0] >= 0) values[group.Key] = plans[0];
                        }
                        catalogComplete = groups.Length > 0 && values.Count == groups.Length;
                        if (!catalogComplete) error = "WO detail contains a Part No without one valid planQty";
                    }
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
            {
                error = "Could not read WO detail";
                logger?.LogWarning(ex, "Could not load WO detail for {WorkOrder}.", order.Wo);
            }
            await using var tx = await targetDb.Database.BeginTransactionAsync(token);
            await ProductionConcurrency.LockWorkOrderAsync(targetDb, order.Wo, token);
            var completed = new List<(string Process, int ActualQty, DateTimeOffset CompletedAt)>();
            if (catalogComplete)
            {
                foreach (var item in values)
                    await targetDb.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO work_order_part_targets(work_order_id,part_no,plan_qty,first_result_at,resolved_at,lookup_status)
                        VALUES ({order.Id},{item.Key},{item.Value},now(),now(),{(short)PartTargetLookupStatus.Ready})
                        ON CONFLICT(work_order_id,part_no) DO UPDATE SET plan_qty=EXCLUDED.plan_qty,
                            resolved_at=EXCLUDED.resolved_at,lookup_status=EXCLUDED.lookup_status,
                            last_lookup_error=NULL,next_retry_at=NULL
                        """, token);
                await targetDb.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO work_order_part_catalogs(work_order_id,loaded_at,part_count)
                    VALUES ({order.Id},now(),{values.Count})
                    ON CONFLICT(work_order_id) DO UPDATE SET loaded_at=EXCLUDED.loaded_at,part_count=EXCLUDED.part_count
                    """, token);
                var processes = await targetDb.WorkOrderProcessSummaries.AsNoTracking()
                    .Where(x => x.WorkOrderRefId == order.Id && x.Status == "ACTIVE")
                    .Select(x => x.ProcessType).ToArrayAsync(token);
                foreach (var process in processes)
                {
                    var completedAt = timeProvider.GetUtcNow();
                    var completedRetentionDays = retentionOptions?.Value.CompletedWorkOrderDays ?? RetentionOptions.MinimumCompletedWorkOrderDays;
                    if (!await PartTargetProgress.CompleteProcessWhenCatalogReachedAsync(targetDb, order.Id, process,
                            completedAt, completedRetentionDays, token)) continue;
                    var actualQty = await targetDb.WorkOrderProcessSummaries.AsNoTracking()
                        .Where(x => x.WorkOrderRefId == order.Id && x.ProcessType == process)
                        .Select(x => x.CurrentPassQty).SingleAsync(token);
                    completed.Add((process, actualQty, completedAt));
                    if (process == ProductionProcesses.ActiveBalance)
                        await targetDb.WorkOrders.Where(x => x.Id == order.Id && x.Status == "ACTIVE")
                            .ExecuteUpdateAsync(setters => setters
                                .SetProperty(x => x.Status, "COMPLETED")
                                .SetProperty(x => x.CompletedAt, completedAt)
                                .SetProperty(x => x.PurgeAfter, completedAt.AddDays(completedRetentionDays))
                                .SetProperty(x => x.UpdatedAt, completedAt), token);
                }
            }
            foreach (var part in claimed)
            {
                int? qty = values.TryGetValue(part, out var found) ? found : null;
                var status = qty.HasValue ? PartTargetLookupStatus.Ready :
                    error == null ? PartTargetLookupStatus.NeedsReview : PartTargetLookupStatus.Pending;
                var reason = qty.HasValue ? null : error ?? "No valid planQty for this Part No in WO detail";
                await targetDb.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE work_order_part_targets SET plan_qty={qty},lookup_status={(short)status},last_lookup_error={reason},
                        resolved_at=CASE WHEN {qty}::integer IS NOT NULL THEN now() ELSE NULL END
                    WHERE work_order_id={order.Id} AND part_no={part} AND lookup_status={(short)PartTargetLookupStatus.Pending}
                    """, token);
            }
            await tx.CommitAsync(token);
            foreach (var item in completed)
                if (completionNotifier is not null)
                    await completionNotifier.NotifyAsync(order.Wo, item.Process, item.ActualQty, item.CompletedAt, token);
        }
    }

    private static bool TryReadPlanQty(System.Text.Json.JsonElement value, out int qty)
    {
        qty = 0;
        if (!decimal.TryParse(value.ToString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var number) ||
            number < 0 || number > int.MaxValue || decimal.Truncate(number) != number) return false;
        qty = (int)number;
        return true;
    }

    private sealed record MachineWorkOrder(string WorkOrder, string? Model, string? PartNo, string? PartName,
        int? ActualQty, int? TargetQty, string? TargetError);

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
