using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Services;
using RotorMonitor.Api.Extensions;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace RotorMonitor.Api.Endpoints;

public static class MachineEndpoints
{
    public sealed record UpdateLocationRequest(string? Location);

    public static RouteGroupBuilder MapMachineEndpoints(this RouteGroupBuilder group)
    {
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
        group.MapGet("/machines/{machineId}/results", GetResultsAsync)
            .WithTags("Machines").WithSummary("Get paged result history for a machine");
        group.MapGet("/machines/{machineId}/results/export", ExportResults)
            .WithTags("Machines").WithSummary("Export all result details for a machine and work order");
        group.MapGet("/machines/{machineId}/production-history", GetProductionHistoryAsync)
            .WithTags("Machines").WithSummary("Get work order and operator history for a machine");
        group.MapGet("/machines/{machineId}/activity-timeline", GetActivityTimelineAsync)
            .WithTags("Machines").WithSummary("Get result-derived work order and operator timeline");
        return group;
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

    private static async Task<IResult> GetResultsAsync(
        string machineId,
        [AsParameters] ResultQueryParameters parameters,
        ResultQueryService service,
        CancellationToken cancellationToken)
    {
        var error = ResultQueryService.Validate(parameters);
        return error is null
            ? Results.Ok(await service.GetByMachineAsync(machineId, parameters, cancellationToken))
            : Results.BadRequest(new { error });
    }

    private static IResult ExportResults(
        string machineId, string? workOrder, string? processType,
        RotorMonitorDbContext db, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(workOrder))
            return Results.BadRequest(new { error = "workOrder is required." });
        if (processType is not null &&
            !ProductionProcesses.All.Contains(ProductionProcesses.Normalize(processType)))
            return Results.BadRequest(new { error = "Unsupported processType." });

        var selectedWorkOrder = workOrder.Trim();
        var query = db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.Disposition == "PRODUCTION" &&
                x.Machine!.MachineId == machineId &&
                x.WorkOrderRecord!.WorkOrderNumber == selectedWorkOrder);
        if (processType is not null)
        {
            var normalizedProcess = ProductionProcesses.Normalize(processType);
            query = query.Where(x => x.ProcessType == normalizedProcess);
        }

        var rows = query.OrderBy(x => x.ResultAt).ThenBy(x => x.Id).Select(x => new
        {
            x.ResultAt,
            x.OperatorId,
            x.SerialNumber,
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
            x.BalanceDetails.Vib1,
            x.BalanceDetails.VibP1,
            x.BalanceDetails.Vib2,
            x.BalanceDetails.VibP2,
            x.BalanceDetails.RpmRef,
            x.BalanceDetails.RpmMax,
            x.BalanceDetails.RpmMin
        });
        var safeMachine = FileNamePart(machineId);
        var safeWorkOrder = FileNamePart(selectedWorkOrder);
        return Results.Stream(async stream =>
        {
            await using var workbook = new FileStream(Path.GetTempFileName(), FileMode.Create,
                FileAccess.ReadWrite, FileShare.None, 81920,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            using var archive = new ZipArchive(workbook, ZipArchiveMode.Create, leaveOpen: true);
            await WriteExcelPackageFilesAsync(archive, cancellationToken);
            var sheetEntry = archive.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest);
            await using var sheetStream = sheetEntry.Open();
            await using var writer = XmlWriter.Create(sheetStream, new XmlWriterSettings
            {
                Async = true,
                Encoding = new UTF8Encoding(false),
                CloseOutput = false
            });
            await writer.WriteStartDocumentAsync();
            await writer.WriteStartElementAsync(null, "worksheet", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
            await writer.WriteStartElementAsync(null, "sheetViews", null);
            await writer.WriteStartElementAsync(null, "sheetView", null);
            await writer.WriteAttributeStringAsync(null, "workbookViewId", null, "0");
            await writer.WriteStartElementAsync(null, "pane", null);
            await writer.WriteAttributeStringAsync(null, "ySplit", null, "1");
            await writer.WriteAttributeStringAsync(null, "topLeftCell", null, "A2");
            await writer.WriteAttributeStringAsync(null, "state", null, "frozen");
            await writer.WriteEndElementAsync();
            await writer.WriteEndElementAsync();
            await writer.WriteEndElementAsync();
            await writer.WriteStartElementAsync(null, "sheetData", null);
            var headers = new[] { "TIME", "OPERATOR ID", "SERIAL NUMBER", "WORK ORDER", "MODEL", "SHIFT",
                "CYCLE TIME", "RESULT", "P1 Mass", "P1 Phase", "P2 Mass", "P2 Phase", "ST Mass", "ST Phase",
                "Vibration 1", "Vibration P1", "Vibration 2", "Vibration P2", "RPM Reference", "RPM Maximum", "RPM Minimum" };
            await writer.WriteStartElementAsync(null, "row", null);
            await writer.WriteAttributeStringAsync(null, "r", null, "1");
            foreach (var header in headers) await WriteTextCellAsync(writer, header, headerStyle: true);
            await writer.WriteEndElementAsync();
            var rowNumber = 2;
            await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                var result = row.Result == "NG" ? "TEST FAIL" : row.Result;
                var values = new object?[]
                {
                    row.ResultAt.ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    row.OperatorId, row.SerialNumber, row.WorkOrder, row.Model, row.Shift, row.CycleTimeSeconds, result,
                    row.P1Mass, row.P1Phase, row.P2Mass, row.P2Phase, row.StMass, row.StPhase,
                    row.Vib1, row.VibP1, row.Vib2, row.VibP2, row.RpmRef, row.RpmMax, row.RpmMin
                };
                await writer.WriteStartElementAsync(null, "row", null);
                await writer.WriteAttributeStringAsync(null, "r", null, rowNumber.ToString(CultureInfo.InvariantCulture));
                foreach (var value in values)
                {
                    if (value is decimal or double or float or int or long)
                        await WriteNumberCellAsync(writer, value);
                    else
                        await WriteTextCellAsync(writer, value?.ToString() ?? "");
                }
                await writer.WriteEndElementAsync();
                rowNumber++;
            }
            await writer.WriteEndElementAsync();
            await writer.WriteStartElementAsync(null, "autoFilter", null);
            await writer.WriteAttributeStringAsync(null, "ref", null, $"A1:U{Math.Max(1, rowNumber - 1)}");
            await writer.WriteEndElementAsync();
            await writer.WriteEndElementAsync();
            await writer.WriteEndDocumentAsync();
            await writer.FlushAsync();
            await writer.DisposeAsync();
            await sheetStream.DisposeAsync();
            archive.Dispose();
            workbook.Position = 0;
            await workbook.CopyToAsync(stream, cancellationToken);
        }, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"{safeMachine}_{safeWorkOrder}_results.xlsx");
    }

    private static async Task WriteExcelPackageFilesAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        await WriteZipEntryAsync(archive, "[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>
            """, cancellationToken);
        await WriteZipEntryAsync(archive, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>
            """, cancellationToken);
        await WriteZipEntryAsync(archive, "xl/workbook.xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Results" sheetId="1" r:id="rId1"/></sheets></workbook>
            """, cancellationToken);
        await WriteZipEntryAsync(archive, "xl/_rels/workbook.xml.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>
            """, cancellationToken);
        await WriteZipEntryAsync(archive, "xl/styles.xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="2"><font/><font><b/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border/></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>
            """, cancellationToken);
    }

    private static async Task WriteZipEntryAsync(ZipArchive archive, string path, string content,
        CancellationToken cancellationToken)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
        await using var entryStream = entry.Open();
        await using var writer = new StreamWriter(entryStream, new UTF8Encoding(false));
        await writer.WriteAsync(content.AsMemory(), cancellationToken);
    }

    private static async Task WriteTextCellAsync(XmlWriter writer, string value, bool headerStyle = false)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@') value = "'" + value;
        await writer.WriteStartElementAsync(null, "c", null);
        await writer.WriteAttributeStringAsync(null, "t", null, "inlineStr");
        if (headerStyle) await writer.WriteAttributeStringAsync(null, "s", null, "1");
        await writer.WriteStartElementAsync(null, "is", null);
        await writer.WriteElementStringAsync(null, "t", null, value);
        await writer.WriteEndElementAsync();
        await writer.WriteEndElementAsync();
    }

    private static async Task WriteNumberCellAsync(XmlWriter writer, object value)
    {
        await writer.WriteStartElementAsync(null, "c", null);
        await writer.WriteElementStringAsync(null, "v", null,
            ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
        await writer.WriteEndElementAsync();
    }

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
