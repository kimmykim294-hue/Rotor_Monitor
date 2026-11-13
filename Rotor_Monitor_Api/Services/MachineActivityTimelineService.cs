using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Services;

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

        var state = await db.MachineProcessStates.SingleOrDefaultAsync(
            x => x.MachineId == machineId && x.ProcessType == processType, cancellationToken);
        if (state?.LastProductionSentAt is { } latestSentAt && serverReceivedAt <= latestSentAt)
            return;
        var previousWorkOrder = Clean(state?.CurrentWorkOrder);
        var previousOperatorId = Clean(state?.CurrentOperatorId);
        var now = timeProvider.GetUtcNow();

        if (previousWorkOrder is null)
        {
            Add("WORK_ORDER_STARTED", previousWorkOrder, previousOperatorId);
        }
        else if (!StringComparer.OrdinalIgnoreCase.Equals(previousWorkOrder, workOrder))
        {
            Add("WORK_ORDER_CHANGED", previousWorkOrder, previousOperatorId);
        }

        if (operatorId is not null && previousOperatorId is null)
        {
            Add("OPERATOR_STARTED", previousWorkOrder, previousOperatorId);
        }
        else if (operatorId is not null &&
                 !StringComparer.OrdinalIgnoreCase.Equals(previousOperatorId, operatorId))
        {
            Add("OPERATOR_CHANGED", previousWorkOrder, previousOperatorId);
        }

        void Add(string eventType, string? oldWorkOrder, string? oldOperatorId) =>
            db.MachineActivityEvents.Add(new MachineActivityEvent
            {
                MachineId = machineId,
                ProcessType = processType,
                EventType = eventType,
                OccurredAt = occurredAt,
                WorkOrder = workOrder,
                PreviousWorkOrder = oldWorkOrder,
                OperatorId = operatorId,
                PreviousOperatorId = oldOperatorId,
                SourceResultEventId = sourceResultEventId,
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
        var query = db.MachineActivityEvents.AsNoTracking()
            .Where(x => x.MachineId == machineId);
        if (parameters.ProcessType is not null)
            query = query.Where(x => x.ProcessType == ProductionProcesses.Normalize(parameters.ProcessType));

        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(x => x.OccurredAt)
            .ThenByDescending(x => x.Id)
            .Skip((parameters.Page - 1) * parameters.PageSize)
            .Take(parameters.PageSize)
            .ToListAsync(cancellationToken);

        return new
        {
            machineId,
            page = parameters.Page,
            pageSize = parameters.PageSize,
            total,
            totalPages = (int)Math.Ceiling(total / (double)parameters.PageSize),
            items = rows.Select(x => new
            {
                x.Id,
                x.EventType,
                x.OccurredAt,
                x.WorkOrder,
                x.PreviousWorkOrder,
                x.OperatorId,
                x.PreviousOperatorId,
                x.SourceResultEventId
            })
        };
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
