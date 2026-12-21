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

public sealed partial class DashboardQueryService
{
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

    private sealed record MachineWorkOrder(string WorkOrder, string? Model, string? PartNo, string? PartName,
        int? ActualQty, int? TargetQty, string? TargetError);
}
