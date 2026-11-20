using RotorMonitor.Api.Contracts;

namespace RotorMonitor.Api.Validation;

public static class ProductionResultRequestValidator
{
    public static string? Validate(ProductionResultRequest? request)
    {
        if (request is null) return "Request body is required.";
        if (request.EventId == Guid.Empty) return "eventId must be a non-empty UUID.";
        if (request.ResultAt == default) return "resultAt is required.";
        if (!UtcTimestampValidator.IsUtc(request.ResultAt))
            return "resultAt must be a UTC timestamp ending with Z.";
        if (request.Machine is null || string.IsNullOrWhiteSpace(request.Machine.MachineId) ||
            string.IsNullOrWhiteSpace(request.Machine.MachineName))
            return "machineId and machineName are required.";
        if (RotorMonitor.Api.Services.MachineRegistrationService.NormalizeMacAddress(
                request.Machine.MacAddress) is null)
            return "machine.macAddress must be a valid 12-digit MAC address.";
        if (request.Production is null || string.IsNullOrWhiteSpace(request.Production.WorkOrder) ||
            string.IsNullOrWhiteSpace(request.Production.SerialNumber))
            return "workOrder and serialNumber are required.";
        if (request.BalanceResult is null || string.IsNullOrWhiteSpace(request.BalanceResult.Result))
            return "balanceResult.result is required.";
        var processType = RotorMonitor.Api.Domain.ProductionProcesses.Normalize(request.ProcessType);
        if (!RotorMonitor.Api.Domain.ProductionProcesses.All.Contains(processType))
            return "processType must be ACTIVE_BALANCE or AUTO_INSERT_MAGNET_RUBBER.";
        if (request.SchemaVersion != 1) return "schemaVersion must be 1.";
        if (request.OperationCode?.Trim().Length > 100) return "operationCode must be at most 100 characters.";
        return null;
    }
}
