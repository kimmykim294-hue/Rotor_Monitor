using RotorMonitor.Api.Production.Services;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Validation;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed class ResultQueryService(RotorMonitorDbContext db)
{
    public static string? Validate(ResultQueryParameters parameters, IQueryCollection? query = null)
    {
        if (query?.ContainsKey("machineId") == true)
            return "The machineId filter has been replaced by macAddress.";
        if (!string.IsNullOrWhiteSpace(parameters.MacAddress) &&
            MachineRegistrationService.NormalizeMacAddress(parameters.MacAddress) == null)
            return "macAddress must contain 12 hexadecimal digits.";
        if (parameters.Page < 1) return "page must be greater than zero.";
        if(parameters.ProcessType is not null && !ProductionProcesses.All.Contains(ProductionProcesses.Normalize(parameters.ProcessType)))return "Unsupported processType.";
        if (parameters.PageSize is < 1 or > 100) return "pageSize must be between 1 and 100.";
        if (!string.IsNullOrWhiteSpace(parameters.Cursor) && !TryDecodeCursor(parameters.Cursor, out _, out _))
            return "cursor is invalid.";
        if (parameters.From is { } from && !UtcTimestampValidator.IsUtc(from))
            return "from must be a UTC timestamp ending with Z.";
        if (parameters.To is { } to && !UtcTimestampValidator.IsUtc(to))
            return "to must be a UTC timestamp ending with Z.";
        if (parameters.From > parameters.To) return "from must be earlier than or equal to to.";
        if (!string.IsNullOrWhiteSpace(parameters.Result) &&
            parameters.Result.Trim().ToUpperInvariant() is not ("PASS" or "FAIL" or "NG"))
            return "result must be PASS, FAIL or NG.";
        if (parameters.Search?.Trim().Length > 200)
            return "search must be at most 200 characters.";
        if (parameters.Sort is not null && parameters.Sort.Trim().ToLowerInvariant() is not ("newest" or "oldest"))
            return "sort must be newest or oldest.";
        return null;
    }

    // Hide a hot tail immediately on publication, even if its deletion spans several worker passes.
    internal static IQueryable<ProductionResultEvent> VisibleResults(RotorMonitorDbContext db) =>
        db.ProductionResultEvents.AsNoTracking().Where(e=>!db.WorkOrderProcessSummaries.Any(s=>
            s.WorkOrderRefId==e.WorkOrderRefId && s.ProcessType==e.ProcessType && s.Status=="ARCHIVED"));

    public async Task<object?> GetByEventIdAsync(Guid eventId, CancellationToken cancellationToken)
    {
        var x = await db.ProductionResultEvents.AsNoTracking().Include(x => x.BalanceDetails)
            .Include(x => x.Machine).Include(x => x.WorkOrderRecord)
            .SingleOrDefaultAsync(x => x.EventId == eventId, cancellationToken);
        return x is null ? null : ToDetail(x, await RotorPartLookup.WarningsAsync(db, x, cancellationToken));
    }

    public Task<object> GetByWorkOrderAsync(
        string workOrder,
        ResultQueryParameters parameters,
        CancellationToken cancellationToken) =>
        GetPagedAsync(parameters, cancellationToken, workOrder: workOrder);

    public Task<object> GetAllAsync(
        ResultQueryParameters parameters,
        CancellationToken cancellationToken) =>
        GetPagedAsync(parameters, cancellationToken);

    public Task<object> GetByMachineAsync(
        string machineId,
        ResultQueryParameters parameters,
        CancellationToken cancellationToken) =>
        GetPagedAsync(parameters, cancellationToken, machineId: machineId);

    private async Task<object> GetPagedAsync(
        ResultQueryParameters parameters,
        CancellationToken cancellationToken,
        string? workOrder = null,
        string? machineId = null)
    {
        var query = ApplyFilters(VisibleResults(db)
            .Where(x => x.Disposition == "PRODUCTION"), parameters);
        if (!string.IsNullOrWhiteSpace(workOrder))
            query = query.Where(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder);
        if (!string.IsNullOrWhiteSpace(machineId))
            query = query.Where(x => x.Machine!.MachineId == machineId);

        var oldestFirst = string.Equals(parameters.Sort?.Trim(), "oldest", StringComparison.OrdinalIgnoreCase);
        // Exact COUNT(*) is intentionally opt-in. On multi-million-row histories it can
        // cost more than fetching the cursor page itself.
        int? total = parameters.IncludeTotal == true
            ? await query.CountAsync(cancellationToken)
            : null;

        if (!string.IsNullOrWhiteSpace(parameters.Cursor) &&
            TryDecodeCursor(parameters.Cursor, out var cursorAt, out var cursorId))
            query = oldestFirst
                ? query.Where(x => x.ResultAt > cursorAt || (x.ResultAt == cursorAt && x.Id > cursorId))
                : query.Where(x => x.ResultAt < cursorAt || (x.ResultAt == cursorAt && x.Id < cursorId));

        var ordered = oldestFirst
            ? query.OrderBy(x => x.ResultAt).ThenBy(x => x.Id)
            : query.OrderByDescending(x => x.ResultAt).ThenByDescending(x => x.Id);
        var rows = await ordered
            .Skip(string.IsNullOrWhiteSpace(parameters.Cursor)
                ? (parameters.Page - 1) * parameters.PageSize
                : 0)
            .Take(parameters.PageSize + 1)
            .Select(x => new
            {
                x.Id,
                x.EventId, x.ExtensionNo,
                x.ProcessType,
                MacAddress = x.Machine!.MachineId,
                MachineName = x.Machine!.MachineName,
                WorkOrder = x.WorkOrderRecord!.WorkOrderNumber,
                Model = db.WorkOrders.Where(workOrder => workOrder.WorkOrderNumber == x.WorkOrderRecord!.WorkOrderNumber)
                    .Select(workOrder => workOrder.Model).FirstOrDefault(),
                x.SerialNumber,
                x.AttemptNo,
                x.Result,
                x.Disposition,
                x.OperatorId,
                x.ResultAt,
                x.ReceivedAt,
                x.Shift,
                x.CycleTimeSeconds,
                x.FailureCode,
                x.PartNo,
                x.PartName
            }).ToListAsync(cancellationToken);
        var hasMore = rows.Count > parameters.PageSize;
        var resultIds = rows.Take(parameters.PageSize).Select(x => x.Id).ToArray();
        var cycleTimes = machineId is not null && resultIds.Length > 0
            ? (await OperatorCycleTimes.ReadAsync(db, machineId, resultIds, parameters.ProcessType,
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, false, cancellationToken))
                .ToDictionary(x => x.Id!.Value)
            : new Dictionary<long, OperatorCycleTimes.Measurement>();
        var deliveries = await ReadDeliveryStatusesAsync(db, resultIds, cancellationToken);
        var items = rows.Take(parameters.PageSize).Select(x =>
        {
            var cycle = cycleTimes.GetValueOrDefault(x.Id);
            var delivery = deliveries.GetValueOrDefault(x.Id);
            var item = new Dictionary<string, object?>
            {
                ["eventId"] = x.EventId,
                ["extensionNo"] = x.ExtensionNo,
                ["processType"] = x.ProcessType,
                ["macAddress"] = x.MacAddress,
                ["machineName"] = x.MachineName,
                ["workOrder"] = x.WorkOrder,
                ["model"] = x.Model,
                ["serialNumber"] = x.SerialNumber,
                ["attemptNo"] = x.AttemptNo,
                ["result"] = x.Result,
                ["disposition"] = x.Disposition,
                ["operatorId"] = x.OperatorId,
                ["resultAt"] = x.ResultAt,
                ["receivedAt"] = x.ReceivedAt,
                ["shift"] = x.Shift,
                ["opCycleTimeSeconds"] = cycle?.ElapsedSeconds,
                ["opCycleActiveSeconds"] = cycle?.ActiveSeconds,
                ["failureCode"] = x.FailureCode,
                ["partNo"] = x.PartNo,
                ["partName"] = x.PartName,
                ["mesLock"] = delivery?.LockInfo,
                ["mesStatus"] = delivery?.State,
                ["mesDetail"] = delivery?.Detail,
                ["mesDeliveryId"] = delivery?.Id
            };
            if (parameters.IncludeTestCycleTime != false)
                item["cycleTimeSeconds"] = x.CycleTimeSeconds;
            return item;
        }).ToList();
        var last = rows.Take(parameters.PageSize).LastOrDefault();

        return new
        {
            page = parameters.Page,
            pageSize = parameters.PageSize,
            total,
            totalPages = total.HasValue ? (int)Math.Ceiling(total.Value / (double)parameters.PageSize) : (int?)null,
            hasMore,
            nextCursor = hasMore && last is not null ? EncodeCursor(last.ResultAt, last.Id) : null,
            items
        };
    }

    internal static async Task<Dictionary<long, DeliveryStatusRow>> ReadDeliveryStatusesAsync(
        RotorMonitorDbContext db, long[] resultIds, CancellationToken cancellationToken)
    {
        if (resultIds.Length == 0) return [];
        return await db.Database.SqlQuery<DeliveryStatusRow>($"""
            SELECT d.result_id AS "Id",
                CASE WHEN l.wo IS NULL THEN mes_delivery_state_name(d.state) ELSE 'WAITING_MES_UNLOCK' END AS "State",
                l.hold_state AS "HoldState", coalesce(l.last_response,d.detail) AS "Detail", l.locked_at AS "LockedAt",
                l.last_attempt_at AS "LastAttemptAt",l.next_retry_at AS "NextRetryAt",l.retry_count AS "RetryCount"
            FROM mes_delivery d LEFT JOIN active_mes_holds l ON l.wo=d.wo AND l.process=d.process
                AND mes_delivery_state_name(d.state) IN ('QUEUED','WAITING_PROFILE','GROUP_NOT_FOUND','SEND_FAILED')
            WHERE d.result_id = ANY({resultIds})
            """).ToDictionaryAsync(x => x.Id, cancellationToken);
    }

    internal sealed record DeliveryStatusRow(long Id, string State, string? HoldState, string? Detail, DateTimeOffset? LockedAt,
        DateTimeOffset? LastAttemptAt, DateTimeOffset? NextRetryAt, long? RetryCount)
    {
        internal object? LockInfo => LockedAt == null ? null : new { HoldState, LockedAt, LastAttemptAt, NextRetryAt, RetryCount };
    }

    private static string EncodeCursor(DateTimeOffset resultAt, long id) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{resultAt.UtcTicks}:{id}"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryDecodeCursor(string value, out DateTimeOffset resultAt, out long id)
    {
        resultAt = default;
        id = default;
        try
        {
            var base64 = value.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(base64)).Split(':');
            return parts.Length == 2 && long.TryParse(parts[0], out var ticks) &&
                long.TryParse(parts[1], out id) &&
                (resultAt = new DateTimeOffset(ticks, TimeSpan.Zero)) != default;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static IQueryable<ProductionResultEvent> ApplyFilters(
        IQueryable<ProductionResultEvent> query,
        ResultQueryParameters parameters)
    {
        if (parameters.From is { } from) query = query.Where(x => x.ResultAt >= from);
        if (parameters.To is { } to) query = query.Where(x => x.ResultAt <= to);
        if (!string.IsNullOrWhiteSpace(parameters.Result))
        {
            var result = parameters.Result.Trim().ToUpperInvariant();
            query = query.Where(x => x.Result == result);
        }
        if (!string.IsNullOrWhiteSpace(parameters.SerialNumber))
        {
            var serialNumber = parameters.SerialNumber.Trim();
            query = query.Where(x => x.SerialNumber == serialNumber);
        }
        if (!string.IsNullOrWhiteSpace(parameters.WorkOrder))
        {
            var workOrder = parameters.WorkOrder.Trim();
            query = query.Where(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder);
        }
        if (!string.IsNullOrWhiteSpace(parameters.MacAddress))
        {
            var machineId = MachineRegistrationService.NormalizeMacAddress(parameters.MacAddress);
            query = query.Where(x => x.Machine!.MachineId == machineId);
        }
        if (!string.IsNullOrWhiteSpace(parameters.ProcessType))
        {
            var processType = ProductionProcesses.Normalize(parameters.ProcessType);
            query = query.Where(x => x.ProcessType == processType);
        }
        if (!string.IsNullOrWhiteSpace(parameters.Shift))
        {
            var shift = parameters.Shift.Trim().ToUpperInvariant();
            query = query.Where(x => x.Shift == shift);
        }
        if (!string.IsNullOrWhiteSpace(parameters.Search))
        {
            var search = parameters.Search.Trim();
            query = query.Where(x => x.SerialNumber == search || x.Machine!.MachineId == search || x.WorkOrderRecord!.WorkOrderNumber == search);
        }
        return query;
    }

    private static object ToDetail(ProductionResultEvent x, ProductionWarning[]? warnings) => new
    {
        warnings,
        x.EventId,
        x.SchemaVersion,
        x.ProcessType, x.ExtensionNo,
        x.ResultAt,
        SentAt = x.ReceivedAt,
        x.ReceivedAt,
        x.Disposition,
        machine = new
        {
            MachineName = x.Machine!.MachineName,
            x.GroupName,
            x.LineName,
            x.StationName,
            x.OperatorId,
            MacAddress = x.Machine!.MachineId
        },
        production = new { WorkOrder = x.WorkOrderRecord!.WorkOrderNumber, x.WorkOrderRecord.Model,
            x.SerialNumber, x.PartNo, x.PartName, x.AttemptNo, x.Shift },
        balanceResult = new
        {
            x.Result,
            x.CycleTimeSeconds,
            failure = new
            {
                code = x.FailureCode,
                message = x.FailureMessage,
                failedStep = x.FailedStep
            },
            measurements = new MeasurementsPayload(
                x.BalanceDetails?.P1Mass,
                x.BalanceDetails?.P1Phase,
                x.BalanceDetails?.P2Mass,
                x.BalanceDetails?.P2Phase,
                x.BalanceDetails?.StMass,
                x.BalanceDetails?.StPhase,
                x.BalanceDetails?.RpmRef,
                x.BalanceDetails?.RpmMax,
                x.BalanceDetails?.RpmMin,
                x.BalanceDetails?.Gav,
                x.BalanceDetails?.Ang)
        }
    };
}
