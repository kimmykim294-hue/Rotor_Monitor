using System.Data;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Realtime;

namespace RotorMonitor.Api.Services;

public sealed class ProductionResultService(
    RotorMonitorDbContext db,
    ShiftResolver shiftResolver,
    MachineRegistrationService machineRegistrationService,
    MachineProductionHistoryService machineProductionHistoryService,
    MachineActivityTimelineService machineActivityTimelineService,
    ProductionHourlySummaryService hourlySummaryService,
    ProductionIssueService productionIssueService,
    WorkOrderAutoProvisionService workOrderAutoProvisionService,
    IHubContext<DashboardHub> dashboardHub,
    IOptions<RetentionOptions> retentionOptions,
    TimeProvider timeProvider,
    PerformanceMetrics performanceMetrics,
    ILogger<ProductionResultService> logger)
{
    private static readonly HashSet<string> ValidResults = ["PASS", "FAIL"];
    private readonly int _retentionDays = retentionOptions.Value.CompletedWorkOrderDays;

    public async Task<ProductionResultAcceptedResponse> AcceptAsync(
        ProductionResultRequest request,
        CancellationToken cancellationToken) =>
        await AcceptAsync(request, timeProvider.GetUtcNow(), cancellationToken);

    public async Task<ProductionResultAcceptedResponse> AcceptAsync(
        ProductionResultRequest request,
        DateTimeOffset serverReceivedAt,
        CancellationToken cancellationToken)
    {
        var ingestionStarted = Stopwatch.GetTimestamp();
        try
        {
            const int maximumAttempts = 4;
            for (var attempt = 1; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // A prior item in a batch, or a rolled-back attempt, must not supply
                // stale tracked totals/entities to the next transaction.
                db.ChangeTracker.Clear();
                try { return await AcceptOnceAsync(request, serverReceivedAt, cancellationToken); }
                catch (Exception exception) when (ProductionConcurrency.IsRetryable(exception))
                {
                    performanceMetrics.RecordIngestionRetry();
                    // AcceptOnceAsync has disposed/rolled back the entire transaction.
                    db.ChangeTracker.Clear();
                    if (attempt >= maximumAttempts) throw new ProductionBusyException(exception);
                    logger.LogWarning("Retrying production event {EventId} after transaction contention; attempt {Attempt}.",
                        request.EventId, attempt);
                    await Task.Delay(TimeSpan.FromMilliseconds(50 * (1 << (attempt - 1)) + Random.Shared.Next(25, 100)),
                        cancellationToken);
                }
            }
        }
        finally
        {
            performanceMetrics.RecordIngestion((long)Stopwatch.GetElapsedTime(ingestionStarted).TotalMilliseconds);
        }
    }

    private async Task<ProductionResultAcceptedResponse> AcceptOnceAsync(
        ProductionResultRequest request,
        DateTimeOffset serverReceivedAt,
        CancellationToken cancellationToken)
    {
        // Compare and persist the same precision used by PostgreSQL timestamps.
        serverReceivedAt = new DateTimeOffset(serverReceivedAt.UtcTicks / 10 * 10, TimeSpan.Zero);
        var processType = ProductionProcesses.Normalize(request.ProcessType);
        var operationCode = string.IsNullOrWhiteSpace(request.OperationCode)
            ? processType
            : request.OperationCode.Trim().ToUpperInvariant();
        var result = request.BalanceResult.Result.Trim().ToUpperInvariant();
        if (!ValidResults.Contains(result))
            throw new ArgumentException("balanceResult.result must be PASS or FAIL.");
        if (request.EventId == Guid.Empty)
            throw new ArgumentException("eventId must be a non-empty UUID.");
        if (request.ResultAt == default)
            throw new ArgumentException("resultAt is required.");
        if (request.ResultAt.Offset != TimeSpan.Zero)
            throw new ArgumentException("resultAt must be a UTC timestamp ending with Z.");

        var duplicate = await db.ProductionResultEvents.AsNoTracking()
            .FirstOrDefaultAsync(x => x.EventId == request.EventId, cancellationToken);
        if (duplicate is not null)
            return new(request.EventId, true, true, duplicate.AttemptNo, duplicate.ReceivedAt);
        var machineId = MachineRegistrationService.NormalizeMacAddress(request.Machine.MacAddress)
            ?? throw new ArgumentException("machine.macAddress must be a valid 12-digit MAC address.");

        await workOrderAutoProvisionService.EnsureExistsAsync(
            request.Production.WorkOrder.Trim(), cancellationToken);

        db.ChangeTracker.Clear();

        await using var transaction = await db.Database.BeginTransactionAsync(
            // Work-order and machine advisory locks below serialize every mutable
            // production aggregate explicitly. ReadCommitted avoids PostgreSQL SSI
            // aborting unrelated machines while unique indexes retain idempotency.
            IsolationLevel.ReadCommitted, cancellationToken);
        try
        {
            var workOrderNo = request.Production.WorkOrder.Trim();
            var serialNumber = request.Production.SerialNumber.Trim();
            var receivedAt = serverReceivedAt;
            var lockStarted = Stopwatch.GetTimestamp();
            await ProductionConcurrency.LockWorkOrderAsync(db, workOrderNo, cancellationToken);
            performanceMetrics.RecordWorkOrderLock((long)Stopwatch.GetElapsedTime(lockStarted).TotalMilliseconds);
            // Serialize incident and production state changes for one machine.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(741902, hashtext({machineId}))", cancellationToken);

            // Recheck inside the protected transaction, not only before taking locks.
            duplicate = await db.ProductionResultEvents.AsNoTracking()
                .FirstOrDefaultAsync(x => x.EventId == request.EventId, cancellationToken);
            if (duplicate is not null)
                return new(request.EventId, true, true, duplicate.AttemptNo, duplicate.ReceivedAt);
            await RejectConflictingSourceAsync(request, machineId, cancellationToken);
            await machineRegistrationService.RegisterFromResultAsync(
                request.Machine, processType, serverReceivedAt, cancellationToken, request.ResultAt);

            var workOrder = await db.WorkOrders.SingleAsync(
                x => x.WorkOrderNumber == workOrderNo, cancellationToken);
            var processSummary = await db.WorkOrderProcessSummaries.SingleOrDefaultAsync(x =>
                x.WorkOrder == workOrderNo && x.ProcessType == processType &&
                x.OperationCode == operationCode, cancellationToken);
            if (processSummary is null)
            {
                processSummary = new WorkOrderProcessSummary
                {
                    WorkOrder = workOrderNo,
                    ProcessType = processType,
                    OperationCode = operationCode
                };
                db.WorkOrderProcessSummaries.Add(processSummary);
            }
            var issueCategory = ProductionIssueService.Classify(request);
            if (processSummary.Status == "ARCHIVED" && issueCategory is null)
                issueCategory = "ARCHIVED_LATE_RESULT";
            var becameCompleted = false;

            var latest = await db.SerialLatestResults.SingleOrDefaultAsync(
                x => x.ProcessType == processType && x.OperationCode == operationCode &&
                    x.WorkOrder == workOrderNo && x.SerialNumber == serialNumber,
                cancellationToken);
            var previousPassingResult = latest?.Result == "PASS"
                ? new { latest.ResultAt, latest.MachineId }
                : null;

            var attemptNo = await db.ProductionResultEvents
                .Where(x => x.ProcessType == processType && x.OperationCode == operationCode &&
                    x.WorkOrder == workOrderNo && x.SerialNumber == serialNumber)
                .Select(x => (int?)x.AttemptNo)
                .MaxAsync(cancellationToken) is { } maxAttempt ? maxAttempt + 1 : 1;

            var entity = new ProductionResultEvent
            {
                EventId = request.EventId,
                SchemaVersion = request.SchemaVersion,
                ProcessType = processType,
                OperationCode = operationCode,
                ResultAt = request.ResultAt,
                // Retain the database column for compatibility, but its value is now
                // authoritative server ingress time rather than a machine timestamp.
                SentAt = receivedAt,
                ReceivedAt = receivedAt,
                MachineId = machineId,
                MachineName = request.Machine.MachineName.Trim(),
                GroupName = request.Machine.GroupName,
                LineName = request.Machine.LineName,
                StationName = request.Machine.StationName,
                OperatorId = request.Machine.OperatorId,
                MacAddress = MachineRegistrationService.NormalizeMacAddress(request.Machine.MacAddress),
                WorkOrder = workOrderNo,
                SerialNumber = serialNumber,
                AttemptNo = attemptNo,
                Result = result,
                Disposition = issueCategory is null ? "PRODUCTION" : issueCategory == "ARCHIVED_LATE_RESULT"
                    ? ProductionIssueService.ArchivedLateDisposition : ProductionIssueService.RejectedDisposition,
                CycleTimeSeconds = request.BalanceResult.CycleTimeSeconds,
                FailureCode = request.BalanceResult.Failure?.Code,
                FailureMessage = request.BalanceResult.Failure?.Message,
                FailedStep = request.BalanceResult.Failure?.FailedStep,
                SubProgram = request.Program?.SubProgram,
                SubProgramVersion = request.Program?.SubProgramVersion,
                PartNo = request.Production.PartNo,
                PartName = request.Production.PartName,
                ItemLogId = request.Traceability?.ItemLogId,
                InlineCkbmId = request.Traceability?.InlineCkbmId,
                KpidCkbmId = request.Traceability?.KpidCkbmId,
                JigIdsJson = JsonSerializer.Serialize(request.Traceability?.JigIds ?? []),
                PointInspection = request.Traceability?.PointInspection,
                SourceLogId = request.Source?.SourceLogId,
                TestItemFilePath = request.Source?.TestItemFilePath,
                LogDataFilePath = request.Source?.LogDataFilePath,
                Shift = shiftResolver.Resolve(request.ResultAt)
            };
            if (processType == ProductionProcesses.ActiveBalance && request.BalanceResult.Measurements is { } measurements)
            {
                entity.BalanceDetails = new BalanceResultDetail
                {
                    P1Mass = measurements.P1Mass,
                    P1Phase = measurements.P1Phase,
                    P2Mass = measurements.P2Mass,
                    P2Phase = measurements.P2Phase,
                    StMass = measurements.StMass,
                    StPhase = measurements.StPhase,
                    Vib1 = measurements.Vib1,
                    VibP1 = measurements.VibP1,
                    Vib2 = measurements.Vib2,
                    VibP2 = measurements.VibP2,
                    RpmRef = measurements.RpmRef,
                    RpmMax = measurements.RpmMax,
                    RpmMin = measurements.RpmMin
                };
            }
            db.ProductionResultEvents.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            if (issueCategory is not null)
            {
                await productionIssueService.RecordIssueAsync(entity, issueCategory, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                try
                {
                    await dashboardHub.Clients.Group(DashboardHub.ProductionEventsGroup).SendAsync("ProductionResultReceived", new
                    {
                        request.EventId,
                        processType,
                        machineId,
                        workOrder = workOrderNo,
                        serialNumber,
                        attemptNo,
                        result,
                        disposition = entity.Disposition,
                        request.ResultAt,
                        receivedAt,
                        passDelta = 0,
                        failDelta = 0,
                        outputDelta = 0
                    }, CancellationToken.None);
                }
                catch (Exception exception)
                {
                    logger.LogWarning(exception, "Production issue notification failed for {EventId}.", request.EventId);
                }
                return new(request.EventId, true, false, attemptNo, receivedAt);
            }
            await hourlySummaryService.RecordAttemptAsync(
                entity.ResultAt, machineId, workOrderNo, processType, operationCode, result,
                entity.CycleTimeSeconds, entity.BalanceDetails?.RpmRef, receivedAt, cancellationToken);

            processSummary.PassAttemptQty += result == "PASS" ? 1 : 0;
            processSummary.FailAttemptQty += result == "FAIL" ? 1 : 0;
            processSummary.FirstResultAt ??= request.ResultAt;
            if (processSummary.LastResultAt is null || request.ResultAt > processSummary.LastResultAt)
                processSummary.LastResultAt = request.ResultAt;
            processSummary.UpdatedAt = receivedAt;
            if (processType == ProductionProcesses.ActiveBalance)
            {
                workOrder.PassAttemptQty += result == "PASS" ? 1 : 0;
                workOrder.FailAttemptQty += result == "FAIL" ? 1 : 0;
            }
            var shiftSummary = await db.WorkOrderShiftSummaries.SingleOrDefaultAsync(
                x => x.WorkOrder == workOrderNo && x.Shift == entity.Shift, cancellationToken);
            if (shiftSummary is null)
            {
                shiftSummary = new WorkOrderShiftSummary
                {
                    WorkOrder = workOrderNo,
                    Shift = entity.Shift
                };
                db.WorkOrderShiftSummaries.Add(shiftSummary);
            }
            shiftSummary.PassAttempts += result == "PASS" ? 1 : 0;
            shiftSummary.FailAttempts += result == "FAIL" ? 1 : 0;
            shiftSummary.UpdatedAt = receivedAt;
            var groupName = request.Machine.GroupName?.Trim() ?? "";
            var stationName = request.Machine.StationName?.Trim() ?? "";
            var lineName = request.Machine.LineName?.Trim() ?? "";
            var productionScope = await db.WorkOrderProductionScopes.SingleOrDefaultAsync(x =>
                x.WorkOrder == workOrderNo && x.GroupName == groupName &&
                x.StationName == stationName && x.LineName == lineName &&
                x.MachineId == machineId, cancellationToken);
            if (productionScope is null)
            {
                productionScope = new WorkOrderProductionScope
                {
                    WorkOrder = workOrderNo,
                    GroupName = groupName,
                    StationName = stationName,
                    LineName = lineName,
                    MachineId = machineId,
                    FirstResultAt = request.ResultAt,
                    LastResultAt = request.ResultAt
                };
                db.WorkOrderProductionScopes.Add(productionScope);
            }
            if (request.ResultAt < productionScope.FirstResultAt) productionScope.FirstResultAt = request.ResultAt;
            if (request.ResultAt > productionScope.LastResultAt) productionScope.LastResultAt = request.ResultAt;
            productionScope.ResultCount++;
            productionScope.UpdatedAt = receivedAt;
            workOrder.FirstResultAt ??= request.ResultAt;
            if (workOrder.LastResultAt is null || request.ResultAt > workOrder.LastResultAt)
                workOrder.LastResultAt = request.ResultAt;

            var becomesLatest = latest is null ||
                attemptNo > latest.AttemptNo ||
                (attemptNo == latest.AttemptNo && request.ResultAt >= latest.ResultAt);

            var outputDelta = 0;
            if (becomesLatest)
            {
                if (previousPassingResult is not null)
                {
                    await hourlySummaryService.AdjustOutputAsync(
                        previousPassingResult.ResultAt,
                        previousPassingResult.MachineId,
                        workOrderNo,
                        processType,
                        operationCode,
                        -1,
                        receivedAt,
                        cancellationToken);
                    outputDelta--;
                }
                if (latest is null)
                {
                    latest = new SerialLatestResult
                    {
                        WorkOrder = workOrderNo,
                        SerialNumber = serialNumber,
                        ProcessType = processType,
                        OperationCode = operationCode
                    };
                    db.SerialLatestResults.Add(latest);
                }
                else if (latest.Result == "PASS") processSummary.CurrentPassQty--;
                else if (latest.Result == "FAIL") processSummary.CurrentFailQty--;

                if (processType == ProductionProcesses.ActiveBalance && latest is not null)
                {
                    if (latest.Result == "PASS") workOrder.CurrentPassQty--;
                    else if (latest.Result == "FAIL") workOrder.CurrentFailQty--;
                }

                latest!.ProductionResultEventId = entity.Id;
                latest.AttemptNo = attemptNo;
                latest.Result = result;
                latest.MachineId = machineId;
                latest.ResultAt = request.ResultAt;

                if (result == "PASS") processSummary.CurrentPassQty++;
                else processSummary.CurrentFailQty++;
                if (processType == ProductionProcesses.ActiveBalance)
                {
                    if (result == "PASS") workOrder.CurrentPassQty++;
                    else workOrder.CurrentFailQty++;
                    workOrder.ActualQty = workOrder.CurrentPassQty;
                }
                if (result == "PASS")
                {
                    await hourlySummaryService.AdjustOutputAsync(
                        request.ResultAt, machineId, workOrderNo, processType, operationCode,
                        1, receivedAt, cancellationToken);
                    outputDelta++;
                }
            }

            if (processSummary.Status == "ACTIVE" && processSummary.CurrentPassQty >= workOrder.TargetQty)
            {
                processSummary.Status = "COMPLETED";
                processSummary.CompletedAt = receivedAt;
                processSummary.PurgeAfter = receivedAt.AddDays(_retentionDays);
                processSummary.CompletionSource = "TARGET_QUANTITY";
                if (processType == ProductionProcesses.ActiveBalance)
                {
                    workOrder.Status = "COMPLETED";
                    workOrder.CompletedAt = receivedAt;
                    workOrder.PurgeAfter = processSummary.PurgeAfter;
                }
                becameCompleted = true;
            }
            workOrder.UpdatedAt = receivedAt;

            await machineActivityTimelineService.TrackFromResultAsync(
                request.EventId,
                machineId,
                workOrderNo,
                request.Machine.OperatorId,
                request.ResultAt,
                receivedAt,
                cancellationToken, processType);
            await machineRegistrationService.TrackResultStateAsync(
                machineId,
                workOrderNo,
                request.Program?.SubProgramVersion,
                request.Machine.OperatorId,
                request.ResultAt,
                receivedAt,
                cancellationToken, processType);
            await machineProductionHistoryService.TrackAsync(
                machineId,
                workOrderNo,
                request.Machine.OperatorId,
                result,
                request.ResultAt,
                cancellationToken, processType);

            await productionIssueService.ConsiderCorrectionAsync(entity, cancellationToken);

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            try
            {
                await dashboardHub.Clients.Group(DashboardHub.ProductionEventsGroup).SendAsync("ProductionResultReceived", new
                {
                    request.EventId,
                    processType,
                    operationCode,
                    machineId,
                    workOrder = workOrderNo,
                    serialNumber,
                    attemptNo,
                    result,
                    request.ResultAt,
                    receivedAt,
                    machineName = request.Machine.MachineName.Trim(),
                    operatorId = request.Machine.OperatorId,
                    shift = entity.Shift,
                    cycleTimeSeconds = entity.CycleTimeSeconds,
                    passDelta = result == "PASS" ? 1 : 0,
                    failDelta = result == "FAIL" ? 1 : 0,
                    outputDelta
                }, CancellationToken.None);
                if (becameCompleted)
                {
                    await dashboardHub.Clients.Group(DashboardHub.ProductionEventsGroup).SendAsync("WorkOrderCompleted", new
                    {
                        workOrder = workOrderNo,
                        processType,
                        operationCode,
                        workOrder.TargetQty,
                        actualQty = processSummary.CurrentPassQty,
                        processSummary.CompletedAt
                    }, CancellationToken.None);
                }
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception,
                    "Production result {EventId} was saved but realtime notification failed.",
                    request.EventId);
            }
            return new(request.EventId, true, false, attemptNo, receivedAt);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var existing = await db.ProductionResultEvents.AsNoTracking()
                .FirstOrDefaultAsync(x => x.EventId == request.EventId, cancellationToken);
            if (existing is not null)
                return new(request.EventId, true, true, existing.AttemptNo, existing.ReceivedAt);
            await RejectConflictingSourceAsync(request, machineId, cancellationToken);
            throw;
        }
    }

    private async Task RejectConflictingSourceAsync(
        ProductionResultRequest request,
        string machineId,
        CancellationToken cancellationToken)
    {
        if (request.Source?.SourceLogId is not { } sourceLogId) return;
        if (await db.ProductionResultEvents.AsNoTracking().AnyAsync(x =>
            x.MachineId == machineId && x.SourceLogId == sourceLogId && x.EventId != request.EventId,
            cancellationToken))
            throw new SourceLogConflictException();
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
