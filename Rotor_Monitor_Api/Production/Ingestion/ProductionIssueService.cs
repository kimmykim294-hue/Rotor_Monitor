using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Production.Services;

public sealed class ProductionIssueService(RotorMonitorDbContext db)
{
    public const string RejectedDisposition = "WO_OR_LINE_REJECTED";
    public const string ArchivedLateDisposition = "ARCHIVED_LATE";

    public static string? Classify(ProductionResultRequest request)
    {
        if (!string.Equals(request.BalanceResult.Result?.Trim(), "FAIL", StringComparison.OrdinalIgnoreCase))
            return null;
        var failure = request.BalanceResult.Failure;
        var message = $"{failure?.Code} {failure?.Message} {failure?.FailedStep}";
        if (Regex.IsMatch(message, @"\bWO[\s_-]*(FULL|CLOSE|CLOSED)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "WO_CLOSED_OR_FULL";
        if (Regex.IsMatch(message, @"\b(MAIN[\s_-]*LINE[\s_-]*LOCK|LINE[\s_-]*AND[\s_-]*MODEL[\s_-]*LOCKED|LINE[\s_-]*LOCKED?)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return "LINE_LOCKED";
        return null;
    }

    public async Task RecordIssueAsync(ProductionResultEvent result, string category, CancellationToken cancellationToken)
    {
        var activeKey = $"{result.Machine!.MachineId}|{result.ProcessType}|{result.WorkOrderRecord!.WorkOrderNumber}|{category}";
        var issue = await db.ProductionIssues.SingleOrDefaultAsync(x => x.ActiveKey != null &&
            x.MachineId==result.Machine!.MachineId && x.WorkOrder==result.WorkOrderRecord!.WorkOrderNumber && x.Category==category &&
            (x.ProcessType==result.ProcessType || x.ProcessType==null), cancellationToken);
        var isNew = issue is null;
        var reopens = issue?.Status switch
        {
            "VERIFYING" => issue.CorrectionResultAt is null || result.ResultAt > issue.CorrectionResultAt,
            "ACKNOWLEDGED" => result.ResultAt > issue.LastResultAt,
            _ => false
        };
        if (issue is null)
        {
            issue = new ProductionIssue
            {
                MachineRefId = result.MachineRefId,
                MachineId = result.Machine!.MachineId,
                ProcessType = result.ProcessType,
                WorkOrder = result.WorkOrderRecord!.WorkOrderNumber,
                WorkOrderRefId = result.WorkOrderRefId,
                Category = category,
                ActiveKey = activeKey,
                FirstSeenAt = result.ReceivedAt
            };
            db.ProductionIssues.Add(issue);
        }
        else if (reopens)
        {
            issue.ReopenedCount++;
            if (issue.Status == "VERIFYING")
            {
                issue.VerificationStartedAt = null;
                issue.CorrectionResultAt = null;
                issue.CorrectionEventId = null;
                issue.CorrectionEventRefId = null;
                issue.CorrectionWorkOrder = null;
                issue.CorrectionWorkOrderRefId = null;
                issue.CorrectionSerialNumber = null;
            }
        }

        // Acknowledging a prior occurrence does not acknowledge a new rejection.
        issue.ProcessType = result.ProcessType;
        issue.ActiveKey = activeKey;
        if (reopens)
            issue.Status = "OPEN";
        issue.LastSeenAt = result.ReceivedAt;
        if (result.ResultAt > issue.LastResultAt) issue.LastResultAt = result.ResultAt;
        issue.OccurrenceCount++;
        issue.LastEventId = result.EventId;
        issue.LastEventRefId = result.Id;
        if (issue.MachineRefId == 0) issue.MachineRefId = result.MachineRefId;
        if (issue.WorkOrderRefId == 0) issue.WorkOrderRefId = result.WorkOrderRefId;
        issue.LastSerialNumber = result.SerialNumber;
        issue.LastFailureCode = result.FailureCode is { Length: > 200 } code ? code[..200] : result.FailureCode;
        issue.LastFailureMessage = result.FailureMessage is { Length: > 4000 } message ? message[..4000] : result.FailureMessage;
        await db.SaveChangesAsync(cancellationToken);
        if (isNew || reopens)
        {
            db.ProductionIssueActions.Add(new ProductionIssueAction
            {
                ProductionIssueId = issue.Id,
                At = result.ReceivedAt,
                Action = isNew ? "OPENED" : "REOPENED",
                Actor = "MACHINE",
                EventId = result.EventId,
                EventRefId = result.Id,
                WorkOrder = result.WorkOrderRecord!.WorkOrderNumber,
                WorkOrderRefId = result.WorkOrderRefId,
                Note = result.FailureCode is { Length: > 1000 } note ? note[..1000] : result.FailureCode
            });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task ConsiderCorrectionAsync(ProductionResultEvent result, CancellationToken cancellationToken)
    {
        var candidates = await db.ProductionIssues.Where(x => x.MachineId == result.Machine!.MachineId &&
            x.ProcessType==result.ProcessType &&
            x.WorkOrder != result.WorkOrderRecord!.WorkOrderNumber && x.ActiveKey != null &&
            x.LastSerialNumber == result.SerialNumber && x.LastResultAt < result.ResultAt)
            .ToListAsync(cancellationToken);
        foreach (var issue in candidates)
        {
            issue.Status = "VERIFYING";
            issue.VerificationStartedAt = result.ReceivedAt;
            issue.CorrectionResultAt = result.ResultAt;
            issue.CorrectionEventId = result.EventId;
            issue.CorrectionEventRefId = result.Id;
            issue.CorrectionWorkOrder = result.WorkOrderRecord!.WorkOrderNumber;
            issue.CorrectionWorkOrderRefId = result.WorkOrderRefId;
            issue.CorrectionSerialNumber = result.SerialNumber;
            db.ProductionIssueActions.Add(new ProductionIssueAction
            {
                ProductionIssueId = issue.Id,
                At = result.ReceivedAt,
                Action = "CORRECTION_DETECTED",
                Actor = "SYSTEM",
                EventId = result.EventId,
                EventRefId = result.Id,
                WorkOrder = result.WorkOrderRecord!.WorkOrderNumber,
                WorkOrderRefId = result.WorkOrderRefId,
                Note = $"Same serial {result.SerialNumber} was recorded under a new WO."
            });
        }
        if (candidates.Count > 0) await db.SaveChangesAsync(cancellationToken);
    }
}
