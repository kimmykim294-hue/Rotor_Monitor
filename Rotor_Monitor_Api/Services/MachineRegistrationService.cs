using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Services;

public sealed class MachineRegistrationService(
    RotorMonitorDbContext db,
    TimeProvider timeProvider)
{

    public Task<string> RegisterFromResultAsync(
        MachinePayload payload,
        string processType,
        DateTimeOffset seenAt,
        CancellationToken cancellationToken,
        DateTimeOffset? resultAt = null) =>
        RegisterAsync(
            payload.MachineId.Trim(),
            payload.MachineName.Trim(),
            payload.GroupName,
            payload.LineName,
            payload.StationName,
            payload.MacAddress,
            null,
            "PRODUCTION_RESULT",
            processType,
            seenAt,
            cancellationToken, resultAt);

    public Task<string> RegisterFromHeartbeatAsync(
        string machineId,
        string macAddress,
        string? deviceName,
        string processType,
        DateTimeOffset seenAt,
        CancellationToken cancellationToken) =>
        RegisterAsync(
            NormalizeMacAddress(macAddress)
                ?? throw new ArgumentException("macAddress must be a valid 12-digit MAC address."),
            machineId.Trim(),
            null,
            null,
            null,
            macAddress,
            deviceName,
            "HEARTBEAT",
            processType,
            seenAt,
            cancellationToken);

    public async Task TrackResultStateAsync(
        string machineId,
        string workOrder,
        string? programVersion,
        string? operatorId,
        DateTimeOffset resultAt,
        DateTimeOffset serverReceivedAt,
        CancellationToken cancellationToken,
        string processType = ProductionProcesses.ActiveBalance)
    {
        machineId = machineId.Trim();
        var profile = await db.MachineProcessStates.SingleAsync(
            x => x.MachineId == machineId && x.ProcessType == processType, cancellationToken);
        if (profile.LastProductionSentAt is null || serverReceivedAt > profile.LastProductionSentAt)
        {
            profile.CurrentWorkOrder = workOrder.Trim();
            profile.ProgramVersion = Clean(programVersion) ?? profile.ProgramVersion;
            profile.CurrentOperatorId = Clean(operatorId) ?? profile.CurrentOperatorId;
            profile.LastProductionSentAt = serverReceivedAt;
            profile.LastResultAt = resultAt;
        }
        var machine = await db.Machines.SingleAsync(x => x.MachineId == machineId, cancellationToken);
        // Buffered data still belongs to its process, but cannot restore an old live job.
        if (machine.ProcessType != processType || resultAt < machine.ProcessChangedAt) return;
        var state = await db.MachineStates.SingleOrDefaultAsync(
            x => x.MachineId == machineId, cancellationToken);
        if (state is null)
        {
            state = new MachineState
            {
                MachineId = machineId,
                Status = MachineStatus.Run,
                LastHeartbeatAt = resultAt
            };
            db.MachineStates.Add(state);
        }

        // Server ingress time follows delivery order even when buffered results carry
        // an older ResultAt. An older/equal delivery must not rewind current work.
        if (state.LastProductionSentAt is not null && serverReceivedAt <= state.LastProductionSentAt) return;
        state.CurrentWorkOrder = workOrder.Trim();
        state.ProgramVersion = Clean(programVersion) ?? state.ProgramVersion;
        state.CurrentOperatorId = Clean(operatorId) ?? state.CurrentOperatorId;
        state.LastProductionSentAt = serverReceivedAt;
        state.UpdatedAt = timeProvider.GetUtcNow();
    }

    private async Task<string> RegisterAsync(
        string machineId,
        string machineName,
        string? groupName,
        string? lineName,
        string? stationName,
        string? macAddress,
        string? deviceName,
        string source,
        string processType,
        DateTimeOffset seenAt,
        CancellationToken cancellationToken,
        DateTimeOffset? resultAt = null)
    {
        processType = ProductionProcesses.Normalize(processType);
        if (!ProductionProcesses.All.Contains(processType))
            throw new ArgumentException("processType must be ACTIVE_BALANCE or AUTO_INSERT_MAGNET_RUBBER.");
        var normalizedMacAddress = NormalizeMacAddress(macAddress);
        if (normalizedMacAddress is null)
            throw new ArgumentException("machine.macAddress must be a valid 12-digit MAC address.");

        // Every persisted relationship uses the normalized MAC as its stable key.
        // The machine-provided id/name remains display metadata only.
        machineId = normalizedMacAddress;
        // The caller's transaction may already hold this lock (heartbeat).
        // PostgreSQL locks cover every API instance and are released only at commit/rollback.
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(741902, hashtext({machineId}))", cancellationToken);
        // MAC address is the stable machine identity. MachineId/MachineName are
        // supplied by the machine application and may be renamed at any time.
        var machine = await db.Machines.SingleOrDefaultAsync(
            x => x.MachineId == normalizedMacAddress, cancellationToken);
        var now = timeProvider.GetUtcNow();
        if (machine is null)
        {
            machine = new Machine
            {
                MachineId = machineId,
                MachineName = MachineDisplayName.Resolve(null, machineName, machineId),
                DeviceName = Clean(deviceName),
                ProcessType = processType,
                GroupName = Clean(groupName),
                LineName = Clean(lineName),
                StationName = Clean(stationName),
                MacAddress = normalizedMacAddress,
                RegistrationSource = source,
                FirstSeenAt = seenAt,
                LastSeenAt = seenAt,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Machines.Add(machine);
        }
        else
        {
            if (source == "HEARTBEAT" && (machine.LastProcessHeartbeatAt is null || seenAt > machine.LastProcessHeartbeatAt))
            {
                machine.MachineName = MachineDisplayName.Resolve(machine.MachineName, machineName, machineId);
                machine.DeviceName = Clean(deviceName) ?? machine.DeviceName;
                if (machine.ProcessType != processType)
                {
                    db.MachineProcessChanges.Add(new MachineProcessChange
                    {
                        MachineId = machineId,
                        PreviousProcessType = machine.ProcessType,
                        ProcessType = processType,
                        ChangedAt = seenAt
                    });
                    machine.ProcessType = processType;
                    machine.ProcessChangedAt = seenAt;
                    machine.GroupName = machine.LineName = machine.StationName = null;
                    await db.MachineStates.Where(x => x.MachineId == machineId)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.CurrentWorkOrder, (string?)null)
                            .SetProperty(x => x.CurrentOperatorId, (string?)null)
                            .SetProperty(x => x.ProgramVersion, (string?)null)
                            .SetProperty(x => x.Status, MachineStatus.Standby)
                            .SetProperty(x => x.StatusMessage, (string?)null), cancellationToken);
                }
            }
            if (source == "PRODUCTION_RESULT" && machine.ProcessType == processType &&
                (machine.ProcessChangedAt is null || resultAt >= machine.ProcessChangedAt) && seenAt >= machine.LastSeenAt)
            {
                machine.MachineName = MachineDisplayName.Resolve(machine.MachineName, machineName, machineId);
                machine.GroupName = Clean(groupName) ?? machine.GroupName;
                machine.LineName = Clean(lineName) ?? machine.LineName;
                machine.StationName = Clean(stationName) ?? machine.StationName;
                machine.MacAddress = normalizedMacAddress ?? machine.MacAddress;
                if (machine.RegistrationSource == "HEARTBEAT")
                    machine.RegistrationSource = source;
            }

            if (seenAt > machine.LastSeenAt)
                machine.LastSeenAt = seenAt;
            machine.UpdatedAt = now;
        }

        if (source == "HEARTBEAT" && (machine.LastProcessHeartbeatAt is null || seenAt > machine.LastProcessHeartbeatAt))
            machine.LastProcessHeartbeatAt = seenAt;
        var profile = await db.MachineProcessStates.SingleOrDefaultAsync(
            x => x.MachineId == machineId && x.ProcessType == processType, cancellationToken);
        if (profile is null)
        {
            profile = new MachineProcessState { MachineId = machineId, ProcessType = processType };
            db.MachineProcessStates.Add(profile);
        }
        if (source == "PRODUCTION_RESULT" && (profile.LastProductionSentAt is null || seenAt > profile.LastProductionSentAt))
        {
            profile.GroupName = Clean(groupName) ?? profile.GroupName;
            profile.LineName = Clean(lineName) ?? profile.LineName;
            profile.StationName = Clean(stationName) ?? profile.StationName;
        }
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return machine.MachineId;
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static string? NormalizeMacAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var normalized = new string(value.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        return normalized.Length == 12 ? normalized : null;
    }
}
