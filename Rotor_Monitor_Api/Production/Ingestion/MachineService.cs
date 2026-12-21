using RotorMonitor.Api.Monitoring.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Realtime;

namespace RotorMonitor.Api.Production.Services;

public sealed class MachineService(
    RotorMonitorDbContext db,
    MachineRegistrationService machineRegistrationService,
    IHubContext<DashboardHub> dashboardHub,
    TimeProvider timeProvider,
    ILogger<MachineService> logger)
{
    private static bool KeepsStatusMessage(string status) =>
        status is MachineStatus.Error or MachineStatus.Maintenance or MachineStatus.Calculate;

    public static string? Validate(HeartbeatRequest request)
    {
        if (request.MachineName?.Length > 150)
            return "machineName must not exceed 150 characters.";
        if (MachineRegistrationService.NormalizeMacAddress(request.MacAddress) is null)
            return "macAddress must be a valid 12-digit MAC address.";
        if (!MachineStatus.TryNormalize(request.Status, out _))
            return "Invalid machine status. Allowed values are ONLINE, OFFLINE, IDLE, MAINTENANCE, CALCULATE, and ALARM (or RUN, STANDBY, and ERROR).";
        if (request.Message?.Length > 1000)
            return "message must not exceed 1000 characters.";
        if (request.DeviceName?.Length > 100)
            return "deviceName must not exceed 100 characters.";
        if (request.MachineVersion?.Length > 100)
            return "machineVersion must not exceed 100 characters.";
        if (!ProductionProcesses.All.Contains(ProductionProcesses.Normalize(request.ProcessType)))
            return "processType must be ACTIVE_BALANCE or AUTO_INSERT_MAGNET_RUBBER.";
        return null;
    }

    public async Task<object> RecordHeartbeatAsync(HeartbeatRequest request,
        CancellationToken cancellationToken)
    {
        // Capture one server-ingress timestamp for the whole heartbeat operation. Machine clocks
        // are intentionally not trusted, so status ordering, statistics and alarms use this value.
        var now = timeProvider.GetUtcNow();
        now = new DateTimeOffset(now.Ticks / 10 * 10, TimeSpan.Zero); // PostgreSQL timestamp precision.
        var machineId = MachineRegistrationService.NormalizeMacAddress(request.MacAddress)!;
        var processType = ProductionProcesses.Normalize(request.ProcessType);
        MachineStatus.TryNormalize(request.Status, out var status);
        await using var heartbeatTransaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(741902, hashtext({machineId}))", cancellationToken);
        var lastProcessHeartbeat = await db.Machines.AsNoTracking().Where(x => x.MachineId == machineId)
            .Select(x => x.LastProcessHeartbeatAt).SingleOrDefaultAsync(cancellationToken);
        if (lastProcessHeartbeat >= now)
            return new { accepted = true, ignoredAsStale = true, macAddress = machineId };
        var registeredMachine = await machineRegistrationService.RegisterFromHeartbeatAsync(
            request.MachineName, request.MacAddress, request.DeviceName, request.MachineVersion, processType,
            now, cancellationToken);

        // Serialize heartbeat transitions with production ingestion. Persist the count and
        // heartbeat atomically, so retries/concurrent heartbeats cannot double count.
        var previousStatus = await db.MachineStates.AsNoTracking()
            .Where(x => x.Machine.MachineId == machineId).Select(x => x.Status)
            .SingleOrDefaultAsync(cancellationToken);
        var updated = await db.MachineStates
            // Ordering was checked against LastProcessHeartbeatAt under the machine lock.
            // Legacy/result timestamps must not block the new assignment's live status.
            .Where(x => x.Machine.MachineId == machineId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, status)
                .SetProperty(x => x.StatusMessage, KeepsStatusMessage(status)
                    ? string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim()
                    : null)
                .SetProperty(x => x.LastHeartbeatAt, now)
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);

        if (updated == 0 && !await db.MachineStates.AsNoTracking()
                .AnyAsync(x => x.Machine.MachineId == machineId, cancellationToken))
        {
            var state = new MachineState
            {
                MachineRefId = registeredMachine.Id,
                Status = status,
                StatusMessage = KeepsStatusMessage(status)
                    ? string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim()
                    : null,
                LastHeartbeatAt = now,
                UpdatedAt = now
            };
            db.MachineStates.Add(state);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                updated = 1;
            }
            catch (DbUpdateException exception) when (
                exception.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.Entry(state).State = EntityState.Detached;
                updated = await db.MachineStates
                    .Where(x => x.Machine.MachineId == machineId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(x => x.Status, status)
                        .SetProperty(x => x.StatusMessage, KeepsStatusMessage(status)
                            ? string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim()
                            : null)
                        .SetProperty(x => x.LastHeartbeatAt, now)
                        .SetProperty(x => x.UpdatedAt, now), cancellationToken);
            }
        }

        if (updated > 0 && StatusStatistics.IsTracked(status) && MachineStatus.NormalizeOrStandby(previousStatus) != status)
        {
            var machineQuery = db.Machines.Where(x => x.MachineId == machineId);
            if (status == MachineStatus.Calculate)
                await machineQuery.ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.CalibrationRequestCount, x => x.CalibrationRequestCount + 1)
                    .SetProperty(x => x.LastCalibrationRequestedAt, now), cancellationToken);
            else if (status == MachineStatus.Error)
                await machineQuery.ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.AlarmCount, x => x.AlarmCount + 1)
                    .SetProperty(x => x.LastAlarmAt, now), cancellationToken);
            else
                await machineQuery.ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.MaintenanceCount, x => x.MaintenanceCount + 1)
                    .SetProperty(x => x.LastMaintenanceAt, now), cancellationToken);
            db.MachineStatusEvents.Add(new MachineStatusEvent
            {
                MachineRefId = registeredMachine.Id,
                ProcessType = processType,
                Status = status,
                OccurredAt = now,
                ReceivedAt = now,
                Message = string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim()
            });
            var profile = await db.MachineProcessStates.SingleAsync(
                x => x.MachineRefId == registeredMachine.Id && x.ProcessType == processType, cancellationToken);
            if (status == MachineStatus.Calculate) { profile.CalibrationRequestCount++; profile.LastCalibrationRequestedAt = now; }
            else if (status == MachineStatus.Error) { profile.AlarmCount++; profile.LastAlarmAt = now; }
            else { profile.MaintenanceCount++; profile.LastMaintenanceAt = now; }
            await db.SaveChangesAsync(cancellationToken);
        }
        await MachineStatusDurations.TrackAsync(db, machineId, processType, status, now, cancellationToken);
        await heartbeatTransaction.CommitAsync(cancellationToken);
        await heartbeatTransaction.DisposeAsync();

        // Also retry completion for an identical heartbeat after a partial failure.
        if (WorkOrderCompletion.IsTargetReachedAlarm(status, request.Message))
            await CompleteCurrentWorkOrderAsync(machineId, now, cancellationToken);

        if (updated == 0)
        {
            var current = await db.MachineStates.AsNoTracking().SingleAsync(
                x => x.Machine.MachineId == machineId, cancellationToken);
            return new
            {
                accepted = true,
                ignoredAsStale = true,
                macAddress = machineId,
                status = current.Status,
                message = current.StatusMessage,
                lastHeartbeatAt = current.LastHeartbeatAt
            };
        }

        var statusMessage = KeepsStatusMessage(status)
            ? string.IsNullOrWhiteSpace(request.Message) ? null : request.Message.Trim()
            : null;
        try
        {
            await dashboardHub.Clients.Group(DashboardHub.ProductionEventsGroup).SendAsync("MachineStateChanged", new
            {
                machineId,
                processType,
                machineVersion = string.IsNullOrWhiteSpace(request.MachineVersion) ? null : request.MachineVersion.Trim(),
                status,
                message = statusMessage,
                lastHeartbeatAt = now
            }, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception,
                "Heartbeat for {MachineId} was saved but realtime notification failed.",
                machineId);
        }
        return new { accepted = true, ignoredAsStale = false, macAddress = machineId, status, message = statusMessage };
    }

    private async Task CompleteCurrentWorkOrderAsync(string machineId, DateTimeOffset occurredAt,
        CancellationToken cancellationToken)
    {
        var candidate = await db.MachineStates.AsNoTracking()
            .Where(x => x.Machine.MachineId == machineId).Select(x => x.CurrentWorkOrderRecord == null ? null : x.CurrentWorkOrderRecord.WorkOrderNumber)
            .SingleOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(candidate)) return;
        logger.LogInformation(
            "Completion alarm from {MachineId} for {WorkOrder} at {OccurredAt} retained as diagnostic only; local part progress is authoritative.",
            machineId, candidate, occurredAt);
    }

    public async Task<object> GetAllAsync(CancellationToken cancellationToken)
    {
        var machines = await db.Machines.AsNoTracking()
            .OrderBy(x => x.MachineId)
            .ToListAsync(cancellationToken);
        var states = await db.MachineStates.AsNoTracking()
            .ToDictionaryAsync(x => x.MachineRefId, cancellationToken);
        var profiles = await db.MachineProcessStates.AsNoTracking()
            .Where(x => x.ProcessType == x.Machine.ProcessType)
            .ToDictionaryAsync(x => x.MachineRefId, cancellationToken);
        var items = machines.Select(machine =>
            ToResponse(machine, states.GetValueOrDefault(machine.Id), profiles.GetValueOrDefault(machine.Id))).ToList();
        return new { total = items.Count, items };
    }

    public async Task<object?> GetByIdAsync(string machineId, CancellationToken cancellationToken)
    {
        var machine = await db.Machines.AsNoTracking().SingleOrDefaultAsync(
            x => x.MachineId == machineId, cancellationToken);
        if (machine is null) return null;
        var state = await db.MachineStates.AsNoTracking().SingleOrDefaultAsync(
            x => x.Machine.MachineId == machineId, cancellationToken);
        var profile = await db.MachineProcessStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.MachineRefId == machine.Id && x.ProcessType == machine.ProcessType, cancellationToken);
        return ToResponse(machine, state, profile);
    }

    private static object ToResponse(
        Machine machine,
        MachineState? state,
        MachineProcessState? profile) => new
        {
            machine.MachineId,
            machine.MachineName,
            machine.DeviceName,
            machine.ProcessType,
            machine.Location,
            machine.CalibrationRequestCount,
            machine.LastCalibrationRequestedAt,
            GroupName = profile?.GroupName,
            LineName = profile?.LineName,
            StationName = profile?.StationName,
            machine.MacAddress,
            machine.IsActive,
            machine.RegistrationSource,
            machine.FirstSeenAt,
            machine.LastSeenAt,
            Status = MachineStatus.NormalizeOrStandby(state?.Status),
            Message = state?.StatusMessage,
            state?.LastHeartbeatAt
        };
}
