using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed record OperatorPerformancePeriod(DateTimeOffset From, DateTimeOffset To, string ProcessType);
public sealed record OperatorPerformanceTotals(int PassAttempts, int MaterialFailAttempts,
    int TestFailAttempts, int Output, int TotalTest, decimal YieldPercent);
public sealed record OperatorLeaderboardItem(int Rank, string OperatorId, OperatorPerformanceTotals Totals,
    int WorkOrderCount, int MachineCount, string[] Machines);
public sealed record OperatorWorkOrderItem(string WorkOrder, string Model, OperatorPerformanceTotals Totals,
    int WorkOrderOutput, decimal ContributionPercent, int OperatorCount, string[] Machines);
public sealed record WorkOrderOperatorItem(string OperatorId, OperatorPerformanceTotals Totals,
    decimal ContributionPercent, string[] Machines);
public sealed record OperatorHourlyItem(DateTimeOffset BucketStart, OperatorPerformanceTotals Totals,
    IReadOnlyList<OperatorHourlyContribution> Operators);
public sealed record OperatorHourlyContribution(string OperatorId, OperatorPerformanceTotals Totals);

public sealed class OperatorPerformanceService(RotorMonitorDbContext db, TimeProvider clock,
    HistoricalDashboardCache? historicalCache = null, IOptions<TimeOptions>? timeOptions = null)
{
    private const int MaximumRangeDays = 31;

    public OperatorPerformancePeriod ValidatePeriod(DateTimeOffset from, DateTimeOffset to, string? processType)
    {
        var process = ProductionProcesses.Normalize(processType);
        if (!ProductionProcesses.All.Contains(process))
            throw new ArgumentException("processType must be ACTIVE_BALANCE or AUTO_INSERT_MAGNET_RUBBER.");
        if (to <= from) throw new ArgumentException("to must be later than from.");
        if (to - from > TimeSpan.FromDays(MaximumRangeDays))
            throw new ArgumentException($"The maximum operator performance range is {MaximumRangeDays} days.");
        if (to > clock.GetUtcNow().AddMinutes(10)) throw new ArgumentException("to cannot be in the future.");
        return new(from.ToUniversalTime(), to.ToUniversalTime(), process);
    }

    private bool IsCompletedDay(OperatorPerformancePeriod period) =>
        period.From < period.To && period.To <= clock.GetUtcNow() &&
        TimeZoneInfo.ConvertTime(period.From, TimeZoneInfo.FindSystemTimeZoneById(
            timeOptions?.Value.PlantTimeZoneId ?? "Asia/Bangkok")).TimeOfDay == TimeSpan.Zero &&
        (period.To == period.From.AddDays(1) || period.To == period.From.AddDays(1).AddTicks(-10));

    public Task<object> GetLeaderboardAsync(OperatorPerformancePeriod period, int limit, CancellationToken token)
    {
        limit = Math.Clamp(limit, 1, 100);
        return historicalCache is not null && IsCompletedDay(period)
            ? historicalCache.GetAsync(("ranking", period, limit), ct => ReadLeaderboardAsync(period, limit, ct), token)
            : ReadLeaderboardAsync(period, limit, token);
    }

    private async Task<object> ReadLeaderboardAsync(OperatorPerformancePeriod period, int limit,
        CancellationToken token)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
        var query = PeriodQuery(period).Where(x => x.OperatorId != OperatorHourlySummaryService.UnassignedOperator);
        var aggregates = await query.GroupBy(x => x.OperatorId).Select(g => new AggregateRow(
                g.Key, g.Sum(x => x.PassAttempts), g.Sum(x => x.MaterialFailAttempts),
                g.Sum(x => x.TestFailAttempts), g.Sum(x => x.Output),
                g.Select(x => x.WorkOrderRefId).Distinct().Count(),
                g.Select(x => x.MachineRefId).Distinct().Count()))
            .ToListAsync(token);
        var selected = OrderRanking(aggregates).Take(limit).ToArray();
        var ids = selected.Select(x => x.OperatorId).ToArray();
        var machineRows = await query.Where(x => ids.Contains(x.OperatorId))
            .Select(x => new { x.OperatorId, x.Machine.MachineId }).Distinct().ToListAsync(token);
        var machines = machineRows.GroupBy(x => x.OperatorId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.MachineId).Order().ToArray());
        var items = selected.Select((row, index) => new OperatorLeaderboardItem(index + 1, row.OperatorId,
            Totals(row), row.WorkOrderCount, row.MachineCount, machines.GetValueOrDefault(row.OperatorId, []))).ToArray();
        return new { generatedAt = clock.GetUtcNow(), period, countingPolicy = "LATEST_PASS_OUTPUT_WITH_ALL_ATTEMPTS", items };
    }

    internal static IOrderedEnumerable<AggregateRow> OrderRanking(IEnumerable<AggregateRow> aggregates) =>
        aggregates.OrderByDescending(x => x.Output)
            .ThenByDescending(x => Yield(x.Pass, x.MaterialFail, x.TestFail))
            .ThenBy(x => x.MaterialFail).ThenBy(x => x.TestFail).ThenBy(x => x.OperatorId);

    public Task<object?> GetOperatorAsync(string operatorId, OperatorPerformancePeriod period,
        int page, int pageSize, CancellationToken token)
    {
        var normalized = NormalizeRequiredOperator(operatorId);
        page = Math.Clamp(page, 1, int.MaxValue / 100);
        pageSize = Math.Clamp(pageSize, 1, 100);
        return historicalCache is not null && IsCompletedDay(period)
            ? historicalCache.GetAsync(("operator", normalized, period, page, pageSize),
                ct => ReadOperatorAsync(normalized, period, page, pageSize, ct), token)
            : ReadOperatorAsync(normalized, period, page, pageSize, token);
    }

    private async Task<object?> ReadOperatorAsync(string normalized, OperatorPerformancePeriod period,
        int page, int pageSize, CancellationToken token)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
        var operatorQuery = PeriodQuery(period).Where(x => x.OperatorId == normalized);
        var summary = await operatorQuery.GroupBy(_ => 1).Select(g => new AggregateRow(normalized,
            g.Sum(x => x.PassAttempts), g.Sum(x => x.MaterialFailAttempts), g.Sum(x => x.TestFailAttempts),
            g.Sum(x => x.Output), g.Select(x => x.WorkOrderRefId).Distinct().Count(),
            g.Select(x => x.MachineRefId).Distinct().Count())).SingleOrDefaultAsync(token);
        if (summary is null) return null;

        var groups = operatorQuery.GroupBy(x => x.WorkOrderRefId);
        var total = summary.WorkOrderCount;
        var aggregateRows = await groups.Select(g => new
            {
                WorkOrderRefId = g.Key,
                Pass = g.Sum(x => x.PassAttempts),
                MaterialFail = g.Sum(x => x.MaterialFailAttempts),
                TestFail = g.Sum(x => x.TestFailAttempts),
                Output = g.Sum(x => x.Output)
            })
            .OrderByDescending(x => x.Output).ThenBy(x => x.WorkOrderRefId).Skip((page - 1) * pageSize)
            .Take(pageSize).ToListAsync(token);
        var workOrderIds = aggregateRows.Select(x => x.WorkOrderRefId).ToArray();
        var workOrders = await db.WorkOrders.AsNoTracking().Where(x => workOrderIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, token);
        var selected = aggregateRows.Select(x =>
        {
            var workOrder = workOrders[x.WorkOrderRefId];
            return new WorkOrderRow(x.WorkOrderRefId, workOrder.WorkOrderNumber, workOrder.Model,
                x.Pass, x.MaterialFail, x.TestFail, x.Output);
        }).ToArray();
        var allRows = PeriodQuery(period).Where(x => workOrderIds.Contains(x.WorkOrderRefId));
        var woTotals = await allRows.GroupBy(x => x.WorkOrderRefId).Select(g => new
        {
            Id = g.Key, Output = g.Sum(x => x.Output), Operators = g.Where(x => x.OperatorId != OperatorHourlySummaryService.UnassignedOperator)
                .Select(x => x.OperatorId).Distinct().Count()
        }).ToDictionaryAsync(x => x.Id, token);
        var machineRows = await operatorQuery.Where(x => workOrderIds.Contains(x.WorkOrderRefId))
            .Select(x => new { x.WorkOrderRefId, x.Machine.MachineId }).Distinct().ToListAsync(token);
        var machines = machineRows.GroupBy(x => x.WorkOrderRefId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.MachineId).Order().ToArray());
        var items = selected.Select(row =>
        {
            var whole = woTotals[row.WorkOrderRefId];
            return new OperatorWorkOrderItem(row.WorkOrder, row.Model, Totals(row), whole.Output,
                Percent(row.Output, whole.Output), whole.Operators, machines.GetValueOrDefault(row.WorkOrderRefId, []));
        }).ToArray();
        return new { generatedAt = clock.GetUtcNow(), period, operatorId = normalized, totals = Totals(summary),
            summary.WorkOrderCount, summary.MachineCount, workOrders = new { page, pageSize, total, items } };
    }

    public async Task<object?> GetWorkOrderOperatorsAsync(string workOrder, OperatorPerformancePeriod period,
        CancellationToken token)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
        var normalizedWo = workOrder.Trim();
        var query = PeriodQuery(period).Where(x => x.WorkOrderRecord.WorkOrderNumber == normalizedWo);
        if (!await query.AnyAsync(token)) return null;
        var rows = await query.GroupBy(x => x.OperatorId).Select(g => new AggregateRow(g.Key, g.Sum(x => x.PassAttempts),
                g.Sum(x => x.MaterialFailAttempts), g.Sum(x => x.TestFailAttempts), g.Sum(x => x.Output), 1,
                g.Select(x => x.MachineRefId).Distinct().Count())).ToListAsync(token);
        var totalOutput = rows.Sum(x => x.Output);
        var unassignedOutput = rows.Where(x => x.OperatorId == OperatorHourlySummaryService.UnassignedOperator).Sum(x => x.Output);
        rows.RemoveAll(x => x.OperatorId == OperatorHourlySummaryService.UnassignedOperator);
        var ids = rows.Select(x => x.OperatorId).ToArray();
        var machineRows = await query.Where(x => ids.Contains(x.OperatorId))
            .Select(x => new { x.OperatorId, x.Machine.MachineId }).Distinct().ToListAsync(token);
        var machines = machineRows.GroupBy(x => x.OperatorId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.MachineId).Order().ToArray());
        var items = rows.OrderByDescending(x => x.Output).ThenBy(x => x.OperatorId).Select(row =>
            new WorkOrderOperatorItem(row.OperatorId, Totals(row), Percent(row.Output, totalOutput),
                machines.GetValueOrDefault(row.OperatorId, []))).ToArray();
        return new { generatedAt = clock.GetUtcNow(), period, workOrder = normalizedWo,
            operatorCount = items.Length, output = totalOutput, unassignedOutput, items };
    }

    public async Task<object?> GetMachineHourlyAsync(string machineId, OperatorPerformancePeriod period,
        CancellationToken token)
    {
        var machineRefId = await db.Machines.AsNoTracking().Where(x => x.MachineId == machineId)
            .Select(x => (long?)x.Id).SingleOrDefaultAsync(token);
        if (machineRefId is null) return null;
        var query = PeriodQuery(period).Where(x => x.MachineRefId == machineRefId.Value);
        var aggregateRows = await query.GroupBy(x => new { x.BucketStart, x.OperatorId }).Select(g => new
            {
                g.Key.BucketStart,
                g.Key.OperatorId,
                Pass = g.Sum(x => x.PassAttempts),
                MaterialFail = g.Sum(x => x.MaterialFailAttempts),
                TestFail = g.Sum(x => x.TestFailAttempts),
                Output = g.Sum(x => x.Output)
            })
            .OrderBy(x => x.BucketStart).ThenBy(x => x.OperatorId).ToListAsync(token);
        var rows = aggregateRows.Select(x => new HourlyRow(x.BucketStart, x.OperatorId, x.Pass,
            x.MaterialFail, x.TestFail, x.Output)).ToArray();
        if (rows.Length == 0) return null;
        var items = rows.GroupBy(x => x.BucketStart).Select(bucket =>
        {
            var operators = bucket.Where(x => x.OperatorId != OperatorHourlySummaryService.UnassignedOperator)
                .Select(x => new OperatorHourlyContribution(x.OperatorId, Totals(x))).ToArray();
            return new OperatorHourlyItem(bucket.Key, Totals(bucket), operators);
        }).ToArray();
        return new { generatedAt = clock.GetUtcNow(), period, machineId, items };
    }

    private IQueryable<OperatorHourlySummary> PeriodQuery(OperatorPerformancePeriod period) =>
        db.OperatorHourlySummaries.AsNoTracking().Where(x => x.ProcessType == period.ProcessType &&
            x.BucketStart >= period.From && x.BucketStart < period.To);

    private static string NormalizeRequiredOperator(string value) => string.IsNullOrWhiteSpace(value)
        ? throw new ArgumentException("operatorId is required.") : value.Trim().ToUpperInvariant();
    private static decimal Percent(int value, int total) => total == 0 ? 0 : Math.Round(value * 100m / total, 2);
    internal static decimal Yield(int pass, int materialFail, int testFail) => Percent(pass, pass + materialFail + testFail);
    private static OperatorPerformanceTotals Totals(AggregateRow x) =>
        new(x.Pass, x.MaterialFail, x.TestFail, x.Output, x.Pass + x.MaterialFail + x.TestFail,
            Yield(x.Pass, x.MaterialFail, x.TestFail));
    private static OperatorPerformanceTotals Totals(WorkOrderRow x) =>
        new(x.Pass, x.MaterialFail, x.TestFail, x.Output, x.Pass + x.MaterialFail + x.TestFail,
            Yield(x.Pass, x.MaterialFail, x.TestFail));
    private static OperatorPerformanceTotals Totals(HourlyRow x) =>
        new(x.Pass, x.MaterialFail, x.TestFail, x.Output, x.Pass + x.MaterialFail + x.TestFail,
            Yield(x.Pass, x.MaterialFail, x.TestFail));
    private static OperatorPerformanceTotals Totals(IEnumerable<HourlyRow> rows)
    {
        var materialized = rows.ToArray();
        return Totals(new AggregateRow("", materialized.Sum(x => x.Pass), materialized.Sum(x => x.MaterialFail),
            materialized.Sum(x => x.TestFail), materialized.Sum(x => x.Output), 0, 0));
    }

    internal sealed record AggregateRow(string OperatorId, int Pass, int MaterialFail, int TestFail,
        int Output, int WorkOrderCount, int MachineCount);
    private sealed record WorkOrderRow(long WorkOrderRefId, string WorkOrder, string Model, int Pass,
        int MaterialFail, int TestFail, int Output);
    private sealed record HourlyRow(DateTimeOffset BucketStart, string OperatorId, int Pass,
        int MaterialFail, int TestFail, int Output);
}
