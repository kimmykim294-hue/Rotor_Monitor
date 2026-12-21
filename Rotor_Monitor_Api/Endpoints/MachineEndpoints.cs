using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Production.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;

using RotorMonitor.Api.Extensions;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using System.Globalization;

namespace RotorMonitor.Api.Endpoints;

public static class MachineEndpoints
{
    public sealed record UpdateLocationRequest(string? Location);

    public static RouteGroupBuilder MapMachineEndpoints(this RouteGroupBuilder group)
    {
        group.MapDelete("/machines/{machineId}", DeleteOfflineMachineAsync)
            .RequireAuthorization(PermissionCatalog.DeleteMachine).WithTags("Machines");
        group.MapGet("/machines/{machineId}/process-history", async (string machineId, int? page,
            RotorMonitor.Api.Data.RotorMonitorDbContext db, CancellationToken cancellationToken) =>
        {
            var currentPage = page ?? 1;
            if (currentPage < 1) return Results.BadRequest(new { error = "page must be positive." });
            var query = from change in db.MachineProcessChanges.AsNoTracking()
                join machine in db.Machines.AsNoTracking() on change.MachineRefId equals machine.Id
                where machine.MachineId == machineId
                select new
                {
                    change.Id,
                    change.MachineRefId,
                    machine.MachineId,
                    change.PreviousProcessType,
                    change.ProcessType,
                    change.ChangedAt
                };
            var total = await query.CountAsync(cancellationToken);
            var items = await query.OrderByDescending(x => x.ChangedAt).ThenByDescending(x => x.Id)
                .Skip((currentPage - 1) * 20).Take(20).ToListAsync(cancellationToken);
            return Results.Ok(new { total, page = currentPage, totalPages = (int)Math.Ceiling(total / 20d), items });
        }).WithTags("Machines");
        group.MapGet("/machines/{machineId}/status-statistics", async (string machineId, string status, int? days, string? processType,
            RotorMonitor.Api.Data.RotorMonitorDbContext db, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var range = days ?? 1;
            if (range is not (1 or 7 or 30)) return Results.BadRequest(new { error = "days must be 1, 7, or 30." });
            if (!RotorMonitor.Api.Domain.MachineStatus.TryNormalize(status, out var normalized) || !StatusStatistics.IsTracked(normalized))
                return Results.BadRequest(new { error = "status must be CALCULATE, ALARM, or MAINTENANCE." });
            if (processType is not null && !RotorMonitor.Api.Domain.ProductionProcesses.All.Contains(RotorMonitor.Api.Domain.ProductionProcesses.Normalize(processType)))
                return Results.BadRequest(new { error = "Unsupported processType." });
            var data = await StatusStatistics.ReadAsync(db, clock, machineId, normalized, range, cancellationToken, processType);
            return data is null ? Results.NotFound() : Results.Ok(data);
        }).WithTags("Machines").WithSummary("Get status episode counts by Bangkok hour or day");
        group.MapGet("/machines/{machineId}/calibration-statistics", async (string machineId, int? days,
            RotorMonitor.Api.Data.RotorMonitorDbContext db, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var range = days ?? 1;
            if (range is not (1 or 7 or 30)) return Results.BadRequest(new { error = "days must be 1, 7, or 30." });
            var data = await CalibrationStatistics.ReadAsync(db, clock, machineId, range, cancellationToken);
            return data is null ? Results.NotFound() : Results.Ok(data);
        }).WithTags("Machines").WithSummary("Get CALCULATE request counts by Bangkok hour or day");
        group.MapPut("/machines/{machineId}/location", async (string machineId,
            UpdateLocationRequest request, RotorMonitor.Api.Data.RotorMonitorDbContext db,
            TimeProvider clock, CancellationToken cancellationToken) =>
        {
            if (request.Location?.Length > 300)
                return Results.BadRequest(new { error = "Location must not exceed 300 characters." });
            var location = string.IsNullOrWhiteSpace(request.Location) ? null : request.Location.Trim();
            var updated = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ExecuteUpdateAsync(
                db.Machines.Where(machine => machine.MachineId == machineId),
                setters => setters.SetProperty(machine => machine.Location, location)
                    .SetProperty(machine => machine.UpdatedAt, clock.GetUtcNow()), cancellationToken);
            return updated == 0 ? Results.NotFound() : Results.Ok(new { machineId, location });
        }).RequireAuthorization(PermissionCatalog.EditMachineLocation).WithTags("Machines")
            .WithSummary("Update a machine's location (Admin or Rotor_Admin)");
        group.MapPost("/machines/heartbeat", RecordHeartbeatAsync)
            .AllowAnonymous()
            .AddEndpointFilter<OptionalBearerEndpointFilter>()
            .RequireRateLimiting("ingestion")
            .WithTags("Machines").WithSummary("Record a machine heartbeat and live status");
        group.MapGet("/machines", GetAllAsync)
            .WithTags("Machines").WithSummary("Get all automatically registered machines");
        group.MapGet("/machines/{machineId}", GetByIdAsync)
            .WithTags("Machines").WithSummary("Get a registered machine and its latest state");
        group.MapGet("/machines/{machineId}/summary", GetSummaryAsync)
            .WithTags("Machines").WithSummary("Get dashboard summary for a machine");
        group.MapGet("/machines/{machineId}/dashboard", GetDashboardAsync)
            .WithTags("Machines").WithSummary("Get complete machine dashboard data and chart buckets");
        group.MapGet("/machines/{machineId}/parameter-trend", GetParameterTrendAsync)
            .WithTags("Machines").WithSummary("Get an aggregated measurement trend for a machine");
        group.MapGet("/machines/{machineId}/op-cycle-time", GetOperatorCycleTimeAsync)
            .WithTags("Machines");
        group.MapGet("/machines/{machineId}/results", GetResultsAsync)
            .WithTags("Machines").WithSummary("Get paged result history for a machine");
        group.MapGet("/work-orders/results/export-parts", GetExportPartsAsync).WithTags("Machines");
        group.MapPost("/work-orders/results/export", ExportWorkOrderAsync).WithTags("Machines");
        group.MapGet("/machines/{machineId}/results/export", ExportResults)
            .WithTags("Machines").WithSummary("Export all result details for a machine and work order");
        group.MapGet("/machines/{machineId}/production-history", GetProductionHistoryAsync)
            .WithTags("Machines").WithSummary("Get work order and operator history for a machine");
        group.MapGet("/machines/{machineId}/activity-timeline", GetActivityTimelineAsync)
            .WithTags("Machines").WithSummary("Get result-derived work order and operator timeline");
        return group;
    }

    private static async Task<IResult> DeleteOfflineMachineAsync(string machineId, RotorMonitorDbContext db,
        TimeProvider clock, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(741902, hashtext({machineId}))", token);
        var id = await db.Machines.Where(x => x.MachineId == machineId)
            .Select(x => (long?)x.Id).SingleOrDefaultAsync(token);
        if (id is null) return Results.NotFound(new { error = "Machine was not found." });
        var cutoff = clock.GetUtcNow() - MachineStatus.HeartbeatTimeout;
        if (await db.MachineStates.AnyAsync(x => x.MachineRefId == id &&
            x.LastHeartbeatAt >= cutoff && x.Status != MachineStatus.Offline, token))
            return Results.Conflict(new { error = "Only offline machines can be deleted." });

        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""DELETE FROM machine_status_spans WHERE "MachineRefId" = {id.Value}""", token);
            await db.MachineStatusEvents.Where(x => x.MachineRefId == id).ExecuteDeleteAsync(token);
            await db.MachineProcessChanges.Where(x => x.MachineRefId == id).ExecuteDeleteAsync(token);
            await db.MachineProcessStates.Where(x => x.MachineRefId == id).ExecuteDeleteAsync(token);
            await db.MachineStates.Where(x => x.MachineRefId == id).ExecuteDeleteAsync(token);
            await db.Machines.Where(x => x.Id == id).ExecuteDeleteAsync(token);
            await transaction.CommitAsync(token);
            return Results.NoContent();
        }
        catch (Npgsql.PostgresException ex) when (ex.SqlState is Npgsql.PostgresErrorCodes.ForeignKeyViolation or "23001")
        {
            return Results.Conflict(new { error = "This machine has linked production records or history and cannot be deleted." });
        }
    }

    private static async Task<IResult> GetSummaryAsync(
        string machineId,
        [AsParameters] DashboardRangeParameters parameters,
        DashboardQueryService service,
        CancellationToken cancellationToken)
    {
        var error = DashboardQueryService.ValidateRange(parameters);
        if (error is not null) return Results.BadRequest(new { error });
        var result = await service.GetMachineSummaryAsync(machineId, parameters, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> GetDashboardAsync(
        string machineId,
        [AsParameters] DashboardRangeParameters parameters,
        DashboardQueryService service,
        CancellationToken cancellationToken)
    {
        var error = DashboardQueryService.ValidateRange(parameters);
        if (error is not null) return Results.BadRequest(new { error });
        var result = await service.GetMachineDashboardAsync(machineId, parameters, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> GetParameterTrendAsync(
        string machineId,
        [AsParameters] ParameterTrendParameters parameters,
        DashboardQueryService service,
        CancellationToken cancellationToken)
    {
        var error = service.ValidateParameterTrend(parameters);
        return error is null
            ? Results.Ok(await service.GetParameterTrendAsync(machineId, parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }

    private static async Task<IResult> GetAllAsync(
        MachineService service, CancellationToken cancellationToken) =>
        Results.Ok(await service.GetAllAsync(cancellationToken));

    private static async Task<IResult> GetByIdAsync(string machineId,
        MachineService service, CancellationToken cancellationToken)
    {
        var result = await service.GetByIdAsync(machineId, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> RecordHeartbeatAsync([FromBody] HeartbeatRequest request,
        MachineService service, CancellationToken cancellationToken)
    {
        var error = MachineService.Validate(request);
        if (error is not null) return Results.BadRequest(new { error });
        return Results.Ok(await service.RecordHeartbeatAsync(request, cancellationToken));
    }

    private static async Task<IResult> GetOperatorCycleTimeAsync(
        string machineId, DateTimeOffset? from, DateTimeOffset? to, string processType, string? workOrder,
        RotorMonitorDbContext db, CancellationToken cancellationToken)
    {
        var process = ProductionProcesses.Normalize(processType);
        var order = string.IsNullOrWhiteSpace(workOrder) ? null : workOrder.Trim();
        var hasRange = from.HasValue || to.HasValue;
        if (!ProductionProcesses.All.Contains(process) ||
            (!hasRange && order is null) ||
            (hasRange && (from is null || to is null || from.Value.Offset != TimeSpan.Zero ||
                to.Value.Offset != TimeSpan.Zero || to < from || to - from > TimeSpan.FromDays(30))))
            return Results.BadRequest(new { error = "Select a supported process and UTC period of up to 30 days." });

        var rows = await OperatorCycleTimes.ReadAsync(db, machineId, [], process,
            from ?? DateTimeOffset.MinValue, to ?? DateTimeOffset.MaxValue, true, cancellationToken, order);
        var summary = rows.SingleOrDefault();
        return Results.Ok(new
        {
            averageSeconds = summary?.ActiveSeconds,
            measuredSamples = summary?.MeasuredSamples ?? 0,
            eligibleSamples = summary?.EligibleSamples ?? 0
        });
    }

    private static async Task<IResult> GetResultsAsync(
        string machineId,
        [AsParameters] ResultQueryParameters parameters,
        HttpRequest request,
        ResultQueryService service,
        CancellationToken cancellationToken)
    {
        var error = ResultQueryService.Validate(parameters, request.Query);
        return error is null
            ? Results.Ok(await service.GetByMachineAsync(machineId, parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }

    public sealed record WorkOrderExport(string WorkOrder, string ProcessType, string[] Parts);

    private static IQueryable<ProductionResultEvent> ProductionRows(RotorMonitorDbContext db, string workOrder) =>
        db.ProductionResultEvents.AsNoTracking().Where(x => x.Disposition == "PRODUCTION" &&
            x.WorkOrderRecord!.WorkOrderNumber == workOrder);

    private static async Task<IResult> GetExportPartsAsync(string workOrder, string processType,
        RotorMonitorDbContext db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(workOrder) || string.IsNullOrWhiteSpace(processType) ||
            !ProductionProcesses.All.Contains(ProductionProcesses.Normalize(processType)))
            return Results.BadRequest(new { error = "Invalid work order or process." });
        var process = ProductionProcesses.Normalize(processType);
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        if (await ProductionArchiveStore.FindAsync(db,workOrder.Trim(),process,ct) is long archive)
        {
            var header=await ProductionArchiveStore.ReadAsync<ProductionArchiveStore.Header>(db,archive,0,ct);
            return Results.Ok(header.Parts.OrderBy(p=>p.Key).Select(p=>new { partNo=p.Key,count=p.Value }));
        }
        var parts = await ProductionRows(db, workOrder.Trim()).Where(x => x.ProcessType == process)
            .GroupBy(x => (x.PartNo ?? "").Trim())
            .Select(g => new { partNo = g.Key, count = g.Count() })
            .OrderBy(x => x.partNo).ToListAsync(ct);
        return Results.Ok(parts);
    }

    private static IResult ExportWorkOrderAsync(WorkOrderExport request, RotorMonitorDbContext db, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ProcessType) || request.Parts is not { Length: > 0 })
            return Results.BadRequest(new { error = "Select a process and at least one part." });
        return WriteResults(null, request.WorkOrder, request.ProcessType, request.Parts, db, ct);
    }

    private static IResult ExportResults(
        string machineId, string? workOrder, string? processType,
        RotorMonitorDbContext db, CancellationToken cancellationToken) =>
        WriteResults(machineId, workOrder, processType, null, db, cancellationToken);

    private static IResult WriteResults(string? machineId, string? workOrder, string? processType,
        string[]? parts, RotorMonitorDbContext db, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(workOrder))
            return Results.BadRequest(new { error = "workOrder is required." });
        if (processType is not null &&
            !ProductionProcesses.All.Contains(ProductionProcesses.Normalize(processType)))
            return Results.BadRequest(new { error = "Unsupported processType." });

        var selectedWorkOrder = workOrder.Trim();
        var query = ProductionRows(db, selectedWorkOrder);
        if (machineId != null) query = query.Where(x => x.Machine!.MachineId == machineId);
        if (parts != null) query = query.Where(x => parts.Contains((x.PartNo ?? "").Trim()));
        if (processType is not null)
        {
            var normalizedProcess = ProductionProcesses.Normalize(processType);
            query = query.Where(x => x.ProcessType == normalizedProcess);
        }

        var rows = query.Select(x => new
        {
            x.Id, x.ProcessType,
            x.ResultAt,
            x.OperatorId,
            x.SerialNumber,
            x.PartNo,
            x.Machine!.MachineId,
            x.Machine.MachineName,
            WorkOrder = x.WorkOrderRecord!.WorkOrderNumber,
            x.WorkOrderRecord.Model,
            x.Shift,
            x.CycleTimeSeconds,
            x.Result,
            x.BalanceDetails!.P1Mass,
            x.BalanceDetails.P1Phase,
            x.BalanceDetails.P2Mass,
            x.BalanceDetails.P2Phase,
            x.BalanceDetails.StMass,
            x.BalanceDetails.StPhase,
            x.BalanceDetails.RpmRef,
            x.BalanceDetails.RpmMax,
            x.BalanceDetails.RpmMin,
            x.BalanceDetails.Gav,
            x.BalanceDetails.Ang, x.ExtensionNo
        });
        var safeMachine = FileNamePart(machineId ?? $"All_{processType}");
        var safeWorkOrder = FileNamePart(selectedWorkOrder);
        return Results.Stream(async stream =>
        {
            await using var workbook = new FileStream(Path.GetTempFileName(), FileMode.Create,
                FileAccess.ReadWrite, FileShare.None, 81920,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            var headers = new[] { "TIME", "OPERATOR ID", "SERIAL NUMBER", "PART NO", "WORK ORDER", "MODEL", "SHIFT",
                "Test Cycle time", "OP Cycle Time (sec)", "RESULT", "P1 Mass", "P1 Phase", "P2 Mass", "P2 Phase", "ST Mass", "ST Phase",
                "RPM Reference", "RPM Maximum", "RPM Minimum", "Cavity", "Ang", "Production Type", "Extension No", "MES Status" };
            if (machineId == null) headers = [.. headers, "MACHINE", "MACHINE ID"];
            using (var document = SpreadsheetDocument.Create(workbook,
                SpreadsheetDocumentType.Workbook, autoSave: true))
            {
                var workbookPart = document.AddWorkbookPart();
                var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
                var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
                stylesPart.Stylesheet = CreateExportStylesheet();
                stylesPart.Stylesheet.Save();
                workbookPart.Workbook = new Workbook(new Sheets(new Sheet
                {
                    Id = workbookPart.GetIdOfPart(worksheetPart),
                    SheetId = 1U,
                    Name = "Results"
                }));
                using (var sheetWriter = OpenXmlWriter.Create(worksheetPart))
                {
                    sheetWriter.WriteStartElement(new Worksheet());
                    sheetWriter.WriteStartElement(new SheetViews());
                    sheetWriter.WriteElement(new SheetView(new Pane
                    {
                        VerticalSplit = 1D,
                        TopLeftCell = "A2",
                        ActivePane = PaneValues.BottomLeft,
                        State = PaneStateValues.Frozen
                    }) { WorkbookViewId = 0U });
                    sheetWriter.WriteEndElement();
                    sheetWriter.WriteStartElement(new SheetData());
                    sheetWriter.WriteStartElement(new Row { RowIndex = 1U });
                    foreach (var header in headers) sheetWriter.WriteElement(CreateTextCell(header, headerStyle: true));
                    sheetWriter.WriteEndElement();
                    uint rowNumber = 2;
                    // Use one snapshot for the exported results and their status history across all batches.
                    await using var snapshot = await db.Database.BeginTransactionAsync(
                        System.Data.IsolationLevel.RepeatableRead, cancellationToken);
                    void WriteRow(object?[] values,string? name,string machine)
                    {
                        if (rowNumber>1048576) throw new InvalidOperationException("Excel row limit exceeded.");
                        sheetWriter.WriteStartElement(new Row { RowIndex = rowNumber });
                        foreach (var value in values)
                            sheetWriter.WriteElement(value is decimal or double or float or int or long
                                ? CreateNumberCell(value)
                                : CreateTextCell(value?.ToString() ?? ""));
                        if (machineId == null)
                        {
                            sheetWriter.WriteElement(CreateTextCell(name ?? machine));
                            sheetWriter.WriteElement(CreateTextCell(machine));
                        }
                        sheetWriter.WriteEndElement();
                        rowNumber++;
                    }
                    foreach (var process in processType is null ? ProductionProcesses.All.AsEnumerable() :
                        new[] { ProductionProcesses.Normalize(processType) })
                    {
                        if (await ProductionArchiveStore.FindAsync(db,selectedWorkOrder,process,cancellationToken) is not long archive)
                            continue;
                        rows=rows.Where(x=>x.ProcessType!=process);
                        var header=await ProductionArchiveStore.ReadAsync<ProductionArchiveStore.Header>(db,archive,0,cancellationToken);
                        var chunks=machineId==null ? Enumerable.Range(1,header.Chunks)
                            : header.Machines.GetValueOrDefault(machineId,[]);
                        foreach(var number in chunks)
                        {
                            var items=await ProductionArchiveStore.ReadAsync<ProductionArchiveStore.Item[]>(db,archive,number,cancellationToken);
                            foreach(var item in items)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                if(machineId!=null && item.Machine!=machineId) continue;
                                if(parts!=null && !parts.Contains(item.Part?.Trim() ?? "")) continue;
                                WriteRow(item.Export(selectedWorkOrder),item.Data[5].GetString(),item.Machine);
                            }
                        }
                    }
                    const int batchSize = 1000;
                    DateTimeOffset? cursorAt = null;
                    long cursorId = 0;
                    while (true)
                    {
                        var remaining = cursorAt is { } after
                            ? rows.Where(x => x.ResultAt > after || (x.ResultAt == after && x.Id > cursorId))
                            : rows;
                        var batch = await remaining.OrderBy(x => x.ResultAt).ThenBy(x => x.Id)
                            .Take(batchSize).ToListAsync(cancellationToken);
                        if (batch.Count == 0) break;
                        var ids = batch.Select(x => x.Id).ToArray();
                        var measurements = await OperatorCycleTimes.ReadResultsAsync(db, ids, cancellationToken);
                        var deliveries = await ResultQueryService.ReadDeliveryStatusesAsync(db, ids, cancellationToken);
                        var cycleTimes = measurements.ToDictionary(x => x.Id!.Value, x => x.ActiveSeconds);
                        foreach (var row in batch)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var result = row.Result == "NG" ? "TEST FAIL" : row.Result;
                            var values = new object?[]
                            {
                                row.ResultAt.ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                                row.OperatorId, row.SerialNumber, row.PartNo, row.WorkOrder, row.Model, row.Shift, row.CycleTimeSeconds,
                                cycleTimes.GetValueOrDefault(row.Id), result,
                                row.P1Mass, row.P1Phase, row.P2Mass, row.P2Phase, row.StMass, row.StPhase,
                                row.RpmRef, row.RpmMax, row.RpmMin, row.Gav, row.Ang,
                                row.ExtensionNo.HasValue ? "OVERPRODUCTION" : "NORMAL", row.ExtensionNo,
                                deliveries.GetValueOrDefault(row.Id)?.State
                            };
                            WriteRow(values,row.MachineName,row.MachineId);
                        }
                        if (batch.Count < batchSize) break;
                        cursorAt = batch[^1].ResultAt;
                        cursorId = batch[^1].Id;
                    }
                    await snapshot.CommitAsync(cancellationToken);
                    sheetWriter.WriteEndElement();
                    var lastColumn = (char)('A' + headers.Length - 1);
                    sheetWriter.WriteElement(new AutoFilter { Reference = $"A1:{lastColumn}{Math.Max(1, rowNumber - 1)}" });
                    sheetWriter.WriteEndElement();
                }
                workbookPart.Workbook.Save();
            }
            workbook.Position = 0;
            await workbook.CopyToAsync(stream, cancellationToken);
        }, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"{safeMachine}_{safeWorkOrder}_results.xlsx");
    }

    private static Stylesheet CreateExportStylesheet() => new(
        new Fonts(new Font(), new Font(new Bold())) { Count = 2U },
        new Fills(
            new Fill(new PatternFill { PatternType = PatternValues.None }),
            new Fill(new PatternFill { PatternType = PatternValues.Gray125 })) { Count = 2U },
        new Borders(new Border()) { Count = 1U },
        new CellStyleFormats(new CellFormat()) { Count = 1U },
        new CellFormats(
            new CellFormat { FontId = 0U, FillId = 0U, BorderId = 0U },
            new CellFormat { FontId = 1U, FillId = 0U, BorderId = 0U, ApplyFont = true }) { Count = 2U },
        new CellStyles(new CellStyle { Name = "Normal", FormatId = 0U, BuiltinId = 0U }) { Count = 1U });

    private static Cell CreateTextCell(string value, bool headerStyle = false)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@') value = "'" + value;
        return new Cell
        {
            DataType = CellValues.InlineString,
            StyleIndex = headerStyle ? 1U : 0U,
            InlineString = new InlineString(new Text(value) { Space = SpaceProcessingModeValues.Preserve })
        };
    }

    private static Cell CreateNumberCell(object value) => new()
    {
        DataType = CellValues.Number,
        CellValue = new CellValue(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture))
    };

    private static string FileNamePart(string value) =>
        string.Concat(value.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));

    private static async Task<IResult> GetProductionHistoryAsync(
        string machineId,
        [AsParameters] ProductionRunQueryParameters parameters,
        MachineProductionHistoryService service,
        CancellationToken cancellationToken)
    {
        var error = MachineProductionHistoryService.Validate(parameters);
        return error is null
            ? Results.Ok(await service.GetAsync(machineId, parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }

    private static async Task<IResult> GetActivityTimelineAsync(
        string machineId,
        [AsParameters] MachineActivityQueryParameters parameters,
        MachineActivityTimelineService service,
        CancellationToken cancellationToken)
    {
        var error = MachineActivityTimelineService.Validate(parameters);
        return error is null
            ? Results.Ok(await service.GetAsync(machineId, parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }
}
