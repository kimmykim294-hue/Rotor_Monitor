using System.Data;
using System.Diagnostics;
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
    OperatorHourlySummaryService operatorHourlySummaryService,
    ProductionIssueService productionIssueService,
    WorkOrderAutoProvisionService workOrderAutoProvisionService,
    IHubContext<DashboardHub> dashboardHub,
    IOptions<RetentionOptions> retentionOptions,
    IOptions<PlanningOptions> planningOptions,
    TimeProvider timeProvider,
    PerformanceMetrics performanceMetrics,
    ILogger<ProductionResultService> logger,
    WorkOrderCompletionNotifier? completionNotifier = null,
    ProductionBroadcastWorker? broadcasts = null)
{
    private static readonly HashSet<string> ValidResults = ["PASS", "FAIL", "NG"];
    private sealed record Allowance(int? Target,int? Extension);
    private readonly int _retentionDays = retentionOptions.Value.CompletedWorkOrderDays;
    private readonly int _planningReceiptDays = Math.Max(1, planningOptions.Value.ReceiptRetentionDays);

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
        var result = request.BalanceResult.Result.Trim().ToUpperInvariant();
        if (!ValidResults.Contains(result))
            throw new ArgumentException("balanceResult.result must be PASS, FAIL or NG.");
        if (request.EventId == Guid.Empty)
            throw new ArgumentException("eventId must be a non-empty UUID.");
        if (request.ResultAt == default)
            throw new ArgumentException("resultAt is required.");
        if (request.ResultAt.Offset != TimeSpan.Zero)
            throw new ArgumentException("resultAt must be a UTC timestamp ending with Z.");
        if (request.ResultAt > serverReceivedAt.AddMinutes(10))
            throw new ArgumentException("resultAt cannot be more than 10 minutes in the future.");

        var duplicate = await db.ProductionResultEvents.AsNoTracking()
            .FirstOrDefaultAsync(x => x.EventId == request.EventId, cancellationToken);
        if (duplicate is not null)
            return await PartTargetProgress.DuplicateAsync(db, duplicate, cancellationToken);
        var machineId = MachineRegistrationService.NormalizeMacAddress(request.Machine.MacAddress)
            ?? throw new ArgumentException("machine.macAddress must be a valid 12-digit MAC address.");

        if (request.ResultAt < timeProvider.GetUtcNow().AddYears(-retentionOptions.Value.HistoryYears) &&
            !await db.WorkOrders.AnyAsync(x => x.WorkOrderNumber == request.Production.WorkOrder.Trim(), cancellationToken))
            throw new ProductionHistoryExpiredException();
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
            await ProductionConcurrency.LockActiveWorkOrderSharedAsync(db, workOrderNo, cancellationToken);
            await ProductionConcurrency.LockProductionSerialAsync(
                db, workOrderNo, processType, serialNumber, cancellationToken);
            performanceMetrics.RecordWorkOrderLock((long)Stopwatch.GetElapsedTime(lockStarted).TotalMilliseconds);
            // Serialize incident and production state changes for one machine.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(741902, hashtext({machineId}))", cancellationToken);

            // Recheck inside the protected transaction, not only before taking locks.
            duplicate = await db.ProductionResultEvents.AsNoTracking()
                .FirstOrDefaultAsync(x => x.EventId == request.EventId, cancellationToken);
            if (duplicate is not null)
                return await PartTargetProgress.DuplicateAsync(db, duplicate, cancellationToken);
            var registeredMachine = await machineRegistrationService.RegisterFromResultAsync(
                request.Machine, processType, serverReceivedAt, cancellationToken, request.ResultAt);

            var workOrder = await db.WorkOrders.SingleAsync(
                x => x.WorkOrderNumber == workOrderNo, cancellationToken);
            await EnsureMachinePlanningFallbackAsync(workOrder, request.Machine.LineName, receivedAt, cancellationToken);
            if ((workOrder.PurgedProcessMask & ProductionProcessValueConverter.ToCode(processType)) != 0)
                throw new ProductionHistoryExpiredException();
            var processStatus = await db.WorkOrderProcessSummaries.AsNoTracking()
                .Where(x => x.WorkOrderRefId == workOrder.Id && x.ProcessType == processType)
                .Select(x => x.Status).SingleOrDefaultAsync(cancellationToken);
            if (processStatus == "COMPLETED")
                throw new WorkOrderProcessFullException(workOrderNo, processType);
            var issueCategory = ProductionIssueService.Classify(request);
            if (processStatus == "ARCHIVED" && issueCategory is null)
                issueCategory = "ARCHIVED_LATE_RESULT";
            var part = string.IsNullOrWhiteSpace(request.Production.PartNo) ? null : PartTargetProgress.Normalize(request.Production.PartNo);
            int? partTarget = null;
            int? extensionNo = null;
            if (issueCategory is null && part != null)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO work_order_part_targets(work_order_id,part_no,first_result_at)
                    VALUES ({workOrder.Id},{part},{receivedAt}) ON CONFLICT DO NOTHING
                    """, cancellationToken);
                var allowance = await db.Database.SqlQuery<Allowance>($"""
                    SELECT t.plan_qty + coalesce(p.additional_qty,0) AS "Target",nullif(p.extension_count,0) AS "Extension"
                    FROM work_order_part_targets t LEFT JOIN work_order_part_progress p ON p.work_order_id=t.work_order_id
                        AND p.part_no=t.part_no AND p.process={ProductionProcessValueConverter.ToCode(processType)}
                    WHERE t.work_order_id={workOrder.Id} AND t.part_no={part}
                    """).SingleAsync(cancellationToken);
                partTarget = allowance.Target;
                extensionNo = allowance.Extension;
            }
            var latest = await db.SerialLatestResults.Include(x => x.ProductionResultEvent)
                .ThenInclude(x => x.Machine).SingleOrDefaultAsync(
                x => x.ProcessType == processType &&
                    x.WorkOrderRefId == workOrder.Id && x.SerialNumber == serialNumber,
                cancellationToken);
            var previousPassingResult = latest?.ProductionResultEvent.Result == "PASS"
                ? new { latest.ProductionResultEvent.ResultAt, latest.ProductionResultEvent.MachineRefId,
                    MachineId = latest.ProductionResultEvent.Machine!.MachineId,
                    latest.ProductionResultEvent.OperatorId }
                : null;
            var previousLatestPart = latest?.ProductionResultEvent.PartNo;
            var previousLatestWasProductionPass = latest?.ProductionResultEvent is
                { Disposition: "PRODUCTION", Result: "PASS" };

            var attemptNo = await db.ProductionResultEvents
                .Where(x => x.ProcessType == processType &&
                    x.WorkOrderRecord!.WorkOrderNumber == workOrderNo && x.SerialNumber == serialNumber)
                .Select(x => (int?)x.AttemptNo)
                .MaxAsync(cancellationToken) is { } maxAttempt ? maxAttempt + 1 : 1;

            var entity = new ProductionResultEvent
            {
                EventId = request.EventId,
                ExtensionNo = extensionNo,
                SchemaVersion = request.SchemaVersion,
                ProcessType = processType,
                ResultAt = request.ResultAt,
                // Retain the database column for compatibility, but its value is now
                // authoritative server ingress time rather than a machine timestamp.
                ReceivedAt = receivedAt,
                MachineRefId = registeredMachine.Id,
                LineName = request.Machine.LineName,
                OperatorId = request.Machine.OperatorId,
                WorkOrderRefId = workOrder.Id,
                SerialNumber = serialNumber,
                AttemptNo = attemptNo,
                Result = result,
                Disposition = issueCategory is null ? "PRODUCTION" : issueCategory == "ARCHIVED_LATE_RESULT"
                    ? ProductionIssueService.ArchivedLateDisposition : ProductionIssueService.RejectedDisposition,
                CycleTimeSeconds = request.BalanceResult.CycleTimeSeconds,
                FailureCode = request.BalanceResult.Failure?.Code,
                FailureMessage = request.BalanceResult.Failure?.Message,
                FailedStep = request.BalanceResult.Failure?.FailedStep,
                PartNo = request.Production.PartNo,
                PartName = request.Production.PartName,
                Shift = shiftResolver.Resolve(request.ResultAt)
            };
            var warnings = await RotorPartLookup.WarningsAsync(db, entity, cancellationToken);
            if (warnings is [var warning])
                logger.LogWarning("{Code} on WO {WO}, event {EventId}, serial {Serial}, part {PartNo}: machine {MachineName}, MES {MesName}",
                    warning.Code, workOrderNo, entity.EventId, serialNumber, warning.PartNo, warning.MachinePartName, warning.MesPartName);
            if (request.BalanceResult.Measurements is { } measurements)
            {
                entity.BalanceDetails = new BalanceResultDetail
                {
                    P1Mass = measurements.P1Mass,
                    P1Phase = measurements.P1Phase,
                    P2Mass = measurements.P2Mass,
                    P2Phase = measurements.P2Phase,
                    StMass = measurements.StMass,
                    StPhase = measurements.StPhase,
                    RpmRef = measurements.RpmRef,
                    RpmMax = measurements.RpmMax,
                    RpmMin = measurements.RpmMin,
                    Gav = measurements.Gav,
                    Ang = measurements.Ang
                };
            }
            db.ProductionResultEvents.Add(entity);
            await db.SaveChangesAsync(cancellationToken);
            var deliveryState = result == "NG" ? "EXCLUDED_NG" : issueCategory is null ? "QUEUED" : "NEEDS_REVIEW";
            if (deliveryState == "QUEUED")
            {
                var hasDestination = entity.PartNo != null && entity.LineName != null &&
                    await db.ModelProfileRoutes.AnyAsync(route =>
                        route.ModelProfile!.ModelName == workOrder.Model &&
                        route.ModelProfile.ProcessType == processType &&
                        route.ModelProfile.Status == "CONFIRMED" &&
                        route.IsActive && route.PartNoCondition == entity.PartNo &&
                        route.LineName == entity.LineName && route.SectionName != null &&
                        route.StationName != null, cancellationToken);
                if (!hasDestination) deliveryState = "WAITING_PROFILE";
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO mes_delivery(result_id,wo,process,result,state,received_at,detail)
                VALUES ({entity.Id},{workOrder.WorkOrderNumber},{ProductionProcessValueConverter.ToCode(processType)},{ProductionResultValueConverter.ToCode(result)},
                        mes_delivery_state_code({deliveryState}),{entity.ReceivedAt},{issueCategory})
                """, cancellationToken);
            if (issueCategory is not null)
            {
                await productionIssueService.RecordIssueAsync(entity, issueCategory, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                try
                {
                    await PublishResultAsync(new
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
                    });
                }
                catch (Exception exception)
                {
                    logger.LogWarning(exception, "Production issue notification failed for {EventId}.", request.EventId);
                }
                return new(request.EventId, true, false, attemptNo, receivedAt, Warnings: warnings);
            }
            await hourlySummaryService.RecordAttemptAsync(
                entity.ResultAt, machineId, workOrderNo, processType, result,
                entity.CycleTimeSeconds, entity.BalanceDetails?.RpmRef, receivedAt, cancellationToken);
            await operatorHourlySummaryService.RecordAttemptAsync(
                entity.ResultAt, entity.OperatorId, entity.MachineRefId, entity.WorkOrderRefId,
                processType, result, entity.CycleTimeSeconds, receivedAt, cancellationToken);

            var currentPassDelta = 0;
            var currentFailDelta = 0;
            var currentTestFailDelta = 0;
            var groupName = "";
            var stationName = "";
            var lineName = request.Machine.LineName?.Trim() ?? "";
            var productionScope = await db.WorkOrderProductionScopes.SingleOrDefaultAsync(x =>
                x.WorkOrderRefId == workOrder.Id && x.GroupName == groupName &&
                x.StationName == stationName && x.LineName == lineName &&
                x.MachineRefId == registeredMachine.Id, cancellationToken);
            if (productionScope is null)
            {
                productionScope = new WorkOrderProductionScope
                {
                    WorkOrderRefId = workOrder.Id,
                    GroupName = groupName,
                    StationName = stationName,
                    LineName = lineName,
                    MachineRefId = registeredMachine.Id,
                    FirstResultAt = request.ResultAt,
                    LastResultAt = request.ResultAt
                };
                db.WorkOrderProductionScopes.Add(productionScope);
            }
            if (productionScope.WorkOrderRefId == 0) productionScope.WorkOrderRefId = workOrder.Id;
            if (productionScope.MachineRefId == 0) productionScope.MachineRefId = registeredMachine.Id;
            if (request.ResultAt < productionScope.FirstResultAt) productionScope.FirstResultAt = request.ResultAt;
            if (request.ResultAt > productionScope.LastResultAt) productionScope.LastResultAt = request.ResultAt;
            productionScope.ResultCount++;
            productionScope.UpdatedAt = receivedAt;
            var becomesLatest = latest is null ||
                attemptNo > latest.ProductionResultEvent.AttemptNo ||
                (attemptNo == latest.ProductionResultEvent.AttemptNo && request.ResultAt >= latest.ProductionResultEvent.ResultAt);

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
                        -1,
                        receivedAt,
                        cancellationToken);
                    await operatorHourlySummaryService.AdjustOutputAsync(
                        previousPassingResult.ResultAt, previousPassingResult.OperatorId,
                        previousPassingResult.MachineRefId, workOrder.Id, processType, -1,
                        receivedAt, cancellationToken);
                    outputDelta--;
                }
                if (latest is null)
                {
                    latest = new SerialLatestResult
                    {
                        WorkOrderRefId = workOrder.Id,
                        SerialNumber = serialNumber,
                        ProcessType = processType,
                    };
                    db.SerialLatestResults.Add(latest);
                }
                else if (latest.ProductionResultEvent.Result == "PASS") currentPassDelta--;
                else if (latest.ProductionResultEvent.Result == "FAIL") currentFailDelta--;
                else if (latest.ProductionResultEvent.Result == "NG") currentTestFailDelta--;

                latest!.ProductionResultEventId = entity.Id;
                if (latest.WorkOrderRefId == 0) latest.WorkOrderRefId = workOrder.Id;
                latest.ProductionResultEvent = entity;

                if (result == "PASS") currentPassDelta++;
                else if (result == "FAIL") currentFailDelta++;
                else currentTestFailDelta++;
                if (result == "PASS")
                {
                    await hourlySummaryService.AdjustOutputAsync(
                        request.ResultAt, machineId, workOrderNo, processType,
                        1, receivedAt, cancellationToken);
                    await operatorHourlySummaryService.AdjustOutputAsync(
                        request.ResultAt, entity.OperatorId, entity.MachineRefId, workOrder.Id,
                        processType, 1, receivedAt, cancellationToken);
                    outputDelta++;
                }
            }

            var summaryChanged = await UpsertProcessSummaryAsync(db, workOrder.Id, processType, result, request.ResultAt,
                receivedAt, currentPassDelta, currentFailDelta, currentTestFailDelta, cancellationToken);
            if (summaryChanged == 0) throw new WorkOrderProcessFullException(workOrderNo, processType);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE work_orders SET "FirstResultAt"=LEAST(COALESCE("FirstResultAt",{request.ResultAt}),{request.ResultAt}),
                    "LastResultAt"=GREATEST(COALESCE("LastResultAt",{request.ResultAt}),{request.ResultAt}),
                    "UpdatedAt"=GREATEST("UpdatedAt",{receivedAt}) WHERE "Id"={workOrder.Id}
                """, cancellationToken);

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
                null,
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
            int? partPass = null;
            var reached = false;
            var processCompleted = false;
            var projectedPartPass = becomesLatest
                ? await PartTargetProgress.ApplyLatestPassDeltaAsync(db, workOrder.Id, processType,
                    previousLatestPart, previousLatestWasProductionPass, part, result == "PASS",
                    receivedAt, cancellationToken)
                : (int?)null;
            if (part != null)
            {
                partPass = becomesLatest
                    ? projectedPartPass!.Value
                    : await PartTargetProgress.CountPassAsync(db, workOrder.Id, processType, part, cancellationToken);
                if (partTarget is int limit && partPass > limit)
                    throw new PartTargetFullException(workOrderNo, part, partPass.Value - 1, limit);
                reached = partTarget is int target && partPass >= target;
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE production_result_events SET part_target_at_accept={partTarget},
                        part_pass_at_accept={partPass.Value} WHERE "Id"={entity.Id}
                    """, cancellationToken);
            }
            processCompleted = await PartTargetProgress.CompleteProcessWhenCatalogReachedAsync(
                db, workOrder.Id, processType, receivedAt, _retentionDays, cancellationToken);
            if (processCompleted && processType == ProductionProcesses.ActiveBalance)
                await db.WorkOrders.Where(x => x.Id == workOrder.Id && x.Status == "ACTIVE")
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.Status, "COMPLETED")
                        .SetProperty(x => x.CompletedAt, receivedAt)
                        .SetProperty(x => x.PurgeAfter, receivedAt.AddDays(_retentionDays))
                        .SetProperty(x => x.UpdatedAt, receivedAt), cancellationToken);
            await ConsumePlanningScheduleAsync(workOrder, receivedAt, cancellationToken);
            int? actualQty = processCompleted && completionNotifier is not null
                ? await db.WorkOrderProcessSummaries.AsNoTracking()
                    .Where(x => x.WorkOrderRefId == workOrder.Id && x.ProcessType == processType)
                    .Select(x => x.CurrentPassQty).SingleAsync(cancellationToken)
                : null;
            await transaction.CommitAsync(cancellationToken);
            try
            {
                await PublishResultAsync(new
                {
                    request.EventId,
                    processType,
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
                    testFailDelta = result == "NG" ? 1 : 0,
                    outputDelta
                });
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception,
                    "Production result {EventId} was saved but realtime notification failed.",
                    request.EventId);
            }
            if (actualQty.HasValue && completionNotifier is not null)
                await completionNotifier.NotifyAsync(workOrderNo, processType, actualQty.Value, receivedAt);
            return new(request.EventId, true, false, attemptNo, receivedAt,
                reached ? "PART_TARGET_REACHED" : "ACCEPTED", workOrderNo, part, partPass, partTarget, warnings);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var existing = await db.ProductionResultEvents.AsNoTracking()
                .FirstOrDefaultAsync(x => x.EventId == request.EventId, cancellationToken);
            if (existing is not null)
                return await PartTargetProgress.DuplicateAsync(db, existing, cancellationToken);
            throw;
        }
    }

    private Task PublishResultAsync(object payload)
    {
        if (broadcasts is null)
            return dashboardHub.Clients.Group(DashboardHub.ProductionEventsGroup)
                .SendAsync("ProductionResultReceived", payload);

        broadcasts.Publish("ProductionResultReceived", payload);
        return Task.CompletedTask;
    }

    private async Task EnsureMachinePlanningFallbackAsync(WorkOrder workOrder, string? lineCode,
        DateTimeOffset receivedAt, CancellationToken token)
    {
        var line = lineCode?.Trim() ?? "";
        if (!(line.StartsWith("AMF", StringComparison.OrdinalIgnoreCase) ||
              line.StartsWith("AHF", StringComparison.OrdinalIgnoreCase) ||
              line.StartsWith("STF", StringComparison.OrdinalIgnoreCase))) return;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM planning_schedule_part_targets t USING planning_schedules p
            WHERE t.planning_schedule_id=p."Id" AND p."WorkOrderNumber"={workOrder.WorkOrderNumber}
              AND p."PreparationStatus"='EXPIRED_UNUSED'
            """, token);
        // SourceScheduleId from Planning is positive. A negative WorkOrder Id is stable,
        // unique and cannot collide with a real Planning schedule. The WO unique index is
        // the final idempotency guard when several machines report the same WO concurrently.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO planning_schedules
                ("SourceScheduleId","ScheduleNo","SourceType","WorkOrderRefId","WorkOrderNumber","Model",
                 "TargetQtySnapshot","LineCode","DpsStartDate","MesStartDate","SourceUpdatedAt","LastSyncedAt",
                 "PreparationStatus","PartTargetsReady","ModelProfileFound","ProfileRouteReady",
                 "ReadyForProduction","ReadyForMesDelivery","AttemptCount")
            VALUES ({-workOrder.Id},{"MACHINE_FALLBACK"},{"MACHINE_FALLBACK"},{workOrder.Id},
                {workOrder.WorkOrderNumber},{workOrder.Model},{workOrder.TargetQty},{line},{receivedAt},{receivedAt},
                {receivedAt},{receivedAt},{"DISCOVERED"},false,false,false,false,false,0)
            ON CONFLICT ("WorkOrderNumber") DO UPDATE SET
                "SourceScheduleId"=EXCLUDED."SourceScheduleId","ScheduleNo"=EXCLUDED."ScheduleNo",
                "SourceType"=EXCLUDED."SourceType","WorkOrderRefId"=EXCLUDED."WorkOrderRefId",
                "Model"=EXCLUDED."Model","TargetQtySnapshot"=EXCLUDED."TargetQtySnapshot",
                "LineCode"=EXCLUDED."LineCode","RouteCode"=NULL,"Flag"=NULL,
                "DpsStartDate"=EXCLUDED."DpsStartDate","MesStartDate"=EXCLUDED."MesStartDate",
                "SourceUpdatedAt"=EXCLUDED."SourceUpdatedAt","LastSyncedAt"=EXCLUDED."LastSyncedAt",
                "PreparationStatus"='DISCOVERED',"PartTargetsReady"=false,"ModelProfileFound"=false,
                "ProfileRouteReady"=false,"ReadyForProduction"=false,"ReadyForMesDelivery"=false,
                "LastError"=NULL,"PreparedAt"=NULL,"NextRetryAt"=NULL,"ExpiredAt"=NULL,"AttemptCount"=0
            WHERE planning_schedules."PreparationStatus"='EXPIRED_UNUSED'
            """, token);
    }

    private async Task ConsumePlanningScheduleAsync(WorkOrder workOrder, DateTimeOffset consumedAt,
        CancellationToken token)
    {
        var schedule = await db.PlanningSchedules.AsNoTracking().Where(x => x.WorkOrderRefId == workOrder.Id &&
                x.SourceType == "PLANNING" && x.PartTargetsReady &&
                (x.PreparationStatus == "READY" || x.PreparationStatus == "OVERDUE_WAITING"))
            .Select(x => new { x.Id, x.SourceScheduleId, x.WorkOrderNumber, x.Model, x.LineCode,
                x.RouteCode, x.DpsStartDate, x.SourceUpdatedAt })
            .SingleOrDefaultAsync(token);
        if (schedule is null) return;
        var fingerprint = PlanningRevisionFingerprint.Create(schedule.SourceScheduleId,
            schedule.DpsStartDate, schedule.RouteCode, schedule.Model, schedule.LineCode);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO planning_schedule_receipts
                ("SourceScheduleId","WorkOrderRefId","WorkOrderNumber","Outcome","RevisionFingerprint",
                 "SourceUpdatedAt","ClosedAt","PurgeAfter")
            VALUES ({schedule.SourceScheduleId},{workOrder.Id},{schedule.WorkOrderNumber},
                {PlanningScheduleReceiptOutcomes.Consumed},{fingerprint},{schedule.SourceUpdatedAt},
                {consumedAt},{consumedAt.AddDays(_planningReceiptDays)})
            ON CONFLICT ("SourceScheduleId") DO UPDATE SET "Outcome"={PlanningScheduleReceiptOutcomes.Consumed},
                "WorkOrderRefId"=EXCLUDED."WorkOrderRefId",
                "RevisionFingerprint"=EXCLUDED."RevisionFingerprint",
                "SourceUpdatedAt"=GREATEST(planning_schedule_receipts."SourceUpdatedAt",EXCLUDED."SourceUpdatedAt"),
                "ClosedAt"=EXCLUDED."ClosedAt","PurgeAfter"=EXCLUDED."PurgeAfter"
            """, token);
        await db.PlanningSchedules.Where(x => x.Id == schedule.Id).ExecuteDeleteAsync(token);
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static Task<int> UpsertProcessSummaryAsync(RotorMonitorDbContext db, long workOrderId, string process,
        string result, DateTimeOffset resultAt, DateTimeOffset updatedAt, int passDelta, int failDelta, int ngDelta,
        CancellationToken token)
    {
        var processCode = ProductionProcessValueConverter.ToCode(process);
        var passAttempt = result == "PASS" ? 1 : 0;
        var failAttempt = result == "FAIL" ? 1 : 0;
        var ngAttempt = result == "NG" ? 1 : 0;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO work_order_process_summaries
                ("WorkOrderRefId","ProcessType","CurrentPassQty","CurrentFailQty","CurrentTestFailQty",
                 "PassAttemptQty","FailAttemptQty","TestFailAttemptQty","Status","FirstResultAt","LastResultAt","UpdatedAt")
            VALUES ({workOrderId},{processCode},{Math.Max(0, passDelta)},{Math.Max(0, failDelta)},{Math.Max(0, ngDelta)},
                    {passAttempt},{failAttempt},{ngAttempt},1,{resultAt},{resultAt},{updatedAt})
            ON CONFLICT ("WorkOrderRefId","ProcessType") DO UPDATE SET
                "CurrentPassQty"=GREATEST(0,work_order_process_summaries."CurrentPassQty"+{passDelta}),
                "CurrentFailQty"=GREATEST(0,work_order_process_summaries."CurrentFailQty"+{failDelta}),
                "CurrentTestFailQty"=GREATEST(0,work_order_process_summaries."CurrentTestFailQty"+{ngDelta}),
                "PassAttemptQty"=work_order_process_summaries."PassAttemptQty"+{passAttempt},
                "FailAttemptQty"=work_order_process_summaries."FailAttemptQty"+{failAttempt},
                "TestFailAttemptQty"=work_order_process_summaries."TestFailAttemptQty"+{ngAttempt},
                "FirstResultAt"=LEAST(COALESCE(work_order_process_summaries."FirstResultAt",{resultAt}),{resultAt}),
                "LastResultAt"=GREATEST(COALESCE(work_order_process_summaries."LastResultAt",{resultAt}),{resultAt}),
                "UpdatedAt"=GREATEST(work_order_process_summaries."UpdatedAt",{updatedAt})
            WHERE work_order_process_summaries."Status"=1
            """, token);
    }
}
