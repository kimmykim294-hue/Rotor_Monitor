using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Services;

public sealed class MachineRegistrationService(
    RotorMonitorDbContext db,
    TimeProvider timeProvider)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RegistrationLocks = new();

    public Task<string> RegisterFromResultAsync(
        MachinePayload payload,
        string processType,
        DateTimeOffset seenAt,
        CancellationToken cancellationToken) =>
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
            cancellationToken);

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
        CancellationToken cancellationToken)
    {
        machineId = machineId.Trim();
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
        CancellationToken cancellationToken)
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
        var identityKey = normalizedMacAddress;
        var registrationLock = RegistrationLocks.GetOrAdd(identityKey, _ => new SemaphoreSlim(1, 1));
        await registrationLock.WaitAsync(cancellationToken);
        try
        {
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
                    MachineName = machineName,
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
                machine.MachineName = machineName;
                if (source == "HEARTBEAT")
                    machine.DeviceName = Clean(deviceName) ?? machine.DeviceName;
                if (!string.Equals(machine.ProcessType, processType, StringComparison.Ordinal))
                    throw new ArgumentException($"Machine is registered as {machine.ProcessType}, not {processType}.");
                if (source == "PRODUCTION_RESULT")
                {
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

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception)
                when (exception.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear();
                if (!await db.Machines.AsNoTracking().AnyAsync(
                    x => x.MachineId == machineId, cancellationToken))
                    throw;
            }

            return machine.MachineId;
        }
        finally
        {
            registrationLock.Release();
            RegistrationLocks.TryRemove(
                new KeyValuePair<string, SemaphoreSlim>(identityKey, registrationLock));
        }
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
