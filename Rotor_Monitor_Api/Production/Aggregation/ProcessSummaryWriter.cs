using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Production.Services;

internal static class ProcessSummaryWriter
{
    internal static Task<int> UpsertProcessSummaryAsync(RotorMonitorDbContext db, long workOrderId, string process,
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
