using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed class MachineProductionHistoryService(RotorMonitorDbContext db)
{
    public async Task TrackAsync(
        string machineId,
        string workOrder,
        string? operatorId,
        string result,
        DateTimeOffset resultAt,
        CancellationToken cancellationToken,
        string processType = ProductionProcesses.ActiveBalance)
    {
        var references = await (from machine in db.Machines
            from order in db.WorkOrders
            where machine.MachineId == machineId && order.WorkOrderNumber == workOrder
            select new { MachineRefId = machine.Id, WorkOrderRefId = order.Id })
            .SingleAsync(cancellationToken);
        var run = await db.MachineProductionRuns.SingleOrDefaultAsync(
            x => x.MachineRefId == references.MachineRefId &&
                x.ProcessType == processType && x.EndedAt == null, cancellationToken);
        var historical = run is not null && (resultAt < run.StartedAt ||
            (run.WorkOrderRefId != references.WorkOrderRefId && resultAt <= run.LastResultAt));
        if (historical)
        {
            // Buffered events belong to their historical run, never close the live run.
            run = await db.MachineProductionRuns.Where(x => x.MachineRefId == references.MachineRefId &&
                    x.ProcessType == processType && x.WorkOrderRefId == references.WorkOrderRefId && x.EndedAt != null &&
                    x.StartedAt <= resultAt && x.EndedAt >= resultAt)
                .OrderByDescending(x => x.StartedAt).ThenByDescending(x => x.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }
        if (run is not null && run.WorkOrderRefId != references.WorkOrderRefId)
        {
            run.EndedAt = resultAt;
            run = null;
        }

        if (run is null)
        {
            run = new MachineProductionRun
            {
                MachineRefId = references.MachineRefId,
                ProcessType = processType,
                WorkOrderRefId = references.WorkOrderRefId,
                StartedAt = resultAt,
                EndedAt = historical ? resultAt : null,
                LastResultAt = resultAt
            };
            db.MachineProductionRuns.Add(run);
            await db.SaveChangesAsync(cancellationToken);
        }

        run.LastResultAt = resultAt > run.LastResultAt ? resultAt : run.LastResultAt;
        run.PassAttempts += result == "PASS" ? 1 : 0;
        run.FailAttempts += result == "FAIL" ? 1 : 0;
        run.TestFailAttempts += result == "NG" ? 1 : 0;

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
            if (resultAt < worker.FirstSeenAt) worker.FirstSeenAt = resultAt;
            if (resultAt > worker.LastSeenAt) worker.LastSeenAt = resultAt;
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
        var query = db.MachineProductionRuns.AsNoTracking()
            .Include(x => x.Machine)
            .Include(x => x.WorkOrderRecord)
            .Where(x => x.Machine!.MachineId == machineId);
        if (parameters.ProcessType is not null)
            query = query.Where(x => x.ProcessType == ProductionProcesses.Normalize(parameters.ProcessType));
        var total = await query.CountAsync(cancellationToken);
        var runs = await query.OrderByDescending(x => x.StartedAt)
            .Skip((parameters.Page - 1) * parameters.PageSize).Take(parameters.PageSize)
            .ToListAsync(cancellationToken);
        var runIds = runs.Select(x => x.Id).ToArray();
        var operators = await db.MachineProductionRunOperators.AsNoTracking()
            .Where(x => runIds.Contains(x.MachineProductionRunId))
            .OrderBy(x => x.FirstSeenAt).ToListAsync(cancellationToken);
        return new
        {
            page = parameters.Page,
            pageSize = parameters.PageSize,
            total,
            totalPages = (int)Math.Ceiling(total / (double)parameters.PageSize),
            items = runs.Select(run => new
            {
                run.Id,
                machineId = run.Machine!.MachineId,
                workOrder = run.WorkOrderRecord!.WorkOrderNumber,
                model = run.WorkOrderRecord.Model,
                run.StartedAt,
                run.EndedAt,
                run.LastResultAt,
                status = run.EndedAt is null ? "RUNNING" : "COMPLETED",
                run.PassAttempts,
                run.FailAttempts,
                run.TestFailAttempts,
                totalAttempts = run.PassAttempts + run.FailAttempts + run.TestFailAttempts,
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
