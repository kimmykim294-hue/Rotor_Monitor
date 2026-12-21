using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed class MachineActivityTimelineService(
    RotorMonitorDbContext db,
    TimeProvider timeProvider)
{
    public async Task TrackFromResultAsync(
        Guid sourceResultEventId,
        string machineId,
        string workOrder,
        string? operatorId,
        DateTimeOffset occurredAt,
        DateTimeOffset serverReceivedAt,
        CancellationToken cancellationToken,
        string processType = ProductionProcesses.ActiveBalance)
    {
        machineId = machineId.Trim();
        workOrder = workOrder.Trim();
        operatorId = Clean(operatorId);

        var refs = await (from machine in db.Machines
            from order in db.WorkOrders
            where machine.MachineId == machineId && order.WorkOrderNumber == workOrder
            select new { MachineRefId = machine.Id, WorkOrderRefId = order.Id })
            .SingleAsync(cancellationToken);
        var state = await db.MachineProcessStates.AsNoTracking()
            .Where(x => x.MachineRefId == refs.MachineRefId && x.ProcessType == processType)
            .Select(x => new
            {
                x.LastProductionSentAt,
                CurrentWorkOrder = x.CurrentWorkOrderRecord == null
                    ? null
                    : x.CurrentWorkOrderRecord.WorkOrderNumber,
                x.CurrentWorkOrderRefId,
                x.CurrentOperatorId
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (state?.LastProductionSentAt is { } latestSentAt && serverReceivedAt <= latestSentAt)
            return;
        var previousWorkOrder = Clean(state?.CurrentWorkOrder);
        var previousOperatorId = Clean(state?.CurrentOperatorId);
        var now = timeProvider.GetUtcNow();
        var previousWorkOrderRefId = state?.CurrentWorkOrderRefId;
        var sourceEventRefId = await db.ProductionResultEvents.Where(x => x.EventId == sourceResultEventId)
            .Select(x => (long?)x.Id).SingleAsync(cancellationToken);

        if (previousWorkOrder is null)
        {
            Add("WORK_ORDER_STARTED", previousOperatorId);
        }
        else if (!StringComparer.OrdinalIgnoreCase.Equals(previousWorkOrder, workOrder))
        {
            Add("WORK_ORDER_CHANGED", previousOperatorId);
        }

        if (operatorId is not null && previousOperatorId is null)
        {
            Add("OPERATOR_STARTED", previousOperatorId);
        }
        else if (operatorId is not null &&
                 !StringComparer.OrdinalIgnoreCase.Equals(previousOperatorId, operatorId))
        {
            Add("OPERATOR_CHANGED", previousOperatorId);
        }

        void Add(string eventType, string? oldOperatorId) =>
            db.MachineActivityEvents.Add(new MachineActivityEvent
            {
                MachineRefId = refs.MachineRefId,
                ProcessType = processType,
                EventType = eventType,
                OccurredAt = occurredAt,
                WorkOrderRefId = refs.WorkOrderRefId,
                PreviousWorkOrderRefId = previousWorkOrderRefId,
                OperatorId = operatorId,
                PreviousOperatorId = oldOperatorId,
                SourceResultEventId = sourceResultEventId,
                SourceResultEventRefId = sourceEventRefId,
                CreatedAt = now
            });
    }

    public static string? Validate(MachineActivityQueryParameters parameters)
    {
        if (parameters.Page < 1)
            return "page must be greater than zero.";
        if (parameters.PageSize is < 1 or > 15)
            return "pageSize must be between 1 and 15.";
        return null;
    }

    public async Task<object> GetAsync(
        string machineId,
        MachineActivityQueryParameters parameters,
        CancellationToken cancellationToken)
    {
        machineId = machineId.Trim();
        var machineRefId = await db.Machines.AsNoTracking()
            .Where(x => x.MachineId == machineId)
            .Select(x => (long?)x.Id)
            .SingleOrDefaultAsync(cancellationToken);
        var query = db.MachineActivityEvents.AsNoTracking()
            .Where(x => x.MachineRefId == machineRefId);
        if (parameters.ProcessType is not null)
            query = query.Where(x => x.ProcessType == ProductionProcesses.Normalize(parameters.ProcessType));

        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(x => x.OccurredAt)
            .ThenByDescending(x => x.Id)
            .Skip((parameters.Page - 1) * parameters.PageSize)
            .Take(parameters.PageSize)
            .Select(x => new
            {
                x.Id,
                x.EventType,
                x.OccurredAt,
                WorkOrder = db.WorkOrders.Where(w => w.Id == x.WorkOrderRefId)
                    .Select(w => w.WorkOrderNumber).Single(),
                PreviousWorkOrder = x.PreviousWorkOrderRefId == null
                    ? null
                    : db.WorkOrders.Where(w => w.Id == x.PreviousWorkOrderRefId)
                        .Select(w => w.WorkOrderNumber).Single(),
                x.OperatorId,
                x.PreviousOperatorId,
                x.SourceResultEventId
            })
            .ToListAsync(cancellationToken);

        return new
        {
            machineId,
            page = parameters.Page,
            pageSize = parameters.PageSize,
            total,
            totalPages = (int)Math.Ceiling(total / (double)parameters.PageSize),
            items = rows
        };
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
