using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Services;

public sealed class MachineProductionHistoryService(
    RotorMonitorDbContext db,
    TimeProvider timeProvider)
{
    public async Task TrackAsync(
        string machineId,
        string workOrder,
        string? operatorId,
        string result,
        DateTimeOffset resultAt,
        CancellationToken cancellationToken)
    {
        var run = await db.MachineProductionRuns.SingleOrDefaultAsync(
            x => x.MachineId == machineId && x.EndedAt == null, cancellationToken);
        if (run is not null && run.WorkOrder != workOrder)
        {
            run.EndedAt = resultAt;
            run.UpdatedAt = timeProvider.GetUtcNow();
            run = null;
        }

        if (run is null)
        {
            run = new MachineProductionRun
            {
                MachineId = machineId,
                WorkOrder = workOrder,
                StartedAt = resultAt,
                LastResultAt = resultAt,
                UpdatedAt = timeProvider.GetUtcNow()
            };
            db.MachineProductionRuns.Add(run);
            await db.SaveChangesAsync(cancellationToken);
        }

        run.LastResultAt = resultAt > run.LastResultAt ? resultAt : run.LastResultAt;
        run.CurrentOperatorId = Clean(operatorId) ?? run.CurrentOperatorId;
        run.PassAttempts += result == "PASS" ? 1 : 0;
        run.FailAttempts += result == "FAIL" ? 1 : 0;
        run.UpdatedAt = timeProvider.GetUtcNow();

        var cleanOperatorId = Clean(operatorId);
        if (cleanOperatorId is not null)
        {
            var worker = await db.MachineProductionRunOperators.SingleOrDefaultAsync(x =>
                x.MachineProductionRunId == run.Id && x.OperatorId == cleanOperatorId,
                cancellationToken);
            if (worker is null)
            {
                worker = new MachineProductionRunOperator
                {
                    MachineProductionRunId = run.Id,
                    OperatorId = cleanOperatorId,
                    FirstSeenAt = resultAt
                };
                db.MachineProductionRunOperators.Add(worker);
            }
            worker.LastSeenAt = resultAt;
            worker.ResultCount++;
        }
    }

    public static string? Validate(ProductionRunQueryParameters parameters)
    {
        if (parameters.Page < 1) return "page must be greater than zero.";
        if (parameters.PageSize is < 1 or > 100) return "pageSize must be between 1 and 100.";
        return null;
    }

    public async Task<object> GetAsync(string machineId, ProductionRunQueryParameters parameters,
        CancellationToken cancellationToken)
    {
        var query = db.MachineProductionRuns.AsNoTracking().Where(x => x.MachineId == machineId);
        var total = await query.CountAsync(cancellationToken);
        var runs = await query.OrderByDescending(x => x.StartedAt)
            .Skip((parameters.Page - 1) * parameters.PageSize).Take(parameters.PageSize)
            .ToListAsync(cancellationToken);
        var runIds = runs.Select(x => x.Id).ToArray();
        var operators = await db.MachineProductionRunOperators.AsNoTracking()
            .Where(x => runIds.Contains(x.MachineProductionRunId))
            .OrderBy(x => x.FirstSeenAt).ToListAsync(cancellationToken);
        var workOrders = runs.Select(x => x.WorkOrder).Distinct().ToArray();
        var models = await db.WorkOrders.AsNoTracking()
            .Where(x => workOrders.Contains(x.WorkOrderNumber))
            .ToDictionaryAsync(x => x.WorkOrderNumber, x => x.Model, cancellationToken);

        return new
        {
            page = parameters.Page,
            pageSize = parameters.PageSize,
            total,
            totalPages = (int)Math.Ceiling(total / (double)parameters.PageSize),
            items = runs.Select(run => new
            {
                run.Id,
                run.MachineId,
                run.WorkOrder,
                model = models.GetValueOrDefault(run.WorkOrder),
                run.StartedAt,
                run.EndedAt,
                run.LastResultAt,
                status = run.EndedAt is null ? "RUNNING" : "COMPLETED",
                run.PassAttempts,
                run.FailAttempts,
                totalAttempts = run.PassAttempts + run.FailAttempts,
                operators = operators.Where(x => x.MachineProductionRunId == run.Id).Select(x => new
                {
                    x.OperatorId,
                    x.FirstSeenAt,
                    x.LastSeenAt,
                    x.ResultCount
                })
            })
        };
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
