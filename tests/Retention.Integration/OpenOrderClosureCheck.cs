using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.Planning.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

using System.Security.Claims;

internal static class OpenOrderClosureCheck
{
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
    public static async Task RunAsync(RotorMonitorDbContext db, RetentionMaintenanceService service,string process)
    {
        const string wo = "JOB-7";
        var admin = new ClaimsPrincipal(new ClaimsIdentity(new[] {
            new Claim(ClaimTypes.Name,"admin-test"),new Claim(ClaimTypes.Role,"Rotor_Admin") }, "test"));
        RetentionMaintenanceService At(DateTimeOffset time) => new(db,
            Microsoft.Extensions.Options.Options.Create(new RotorMonitor.Api.Options.RetentionOptions { BatchSize=2 }),
            Microsoft.Extensions.Options.Options.Create(new RotorMonitor.Api.Options.TimeOptions()),
            new TestClock(time),NullLogger<RetentionMaintenanceService>.Instance);
        var notifier = new WorkOrderCompletionNotifier(null!,NullLogger<WorkOrderCompletionNotifier>.Instance);
        var scope = db.WorkOrderProcessSummaries.Local.Single(s=>s.WorkOrderRecord!.WorkOrderNumber==wo);
        scope.PassAttemptQty=scope.CurrentPassQty=1;
        var source = db.ProductionResultEvents.Local.Single(e=>e.WorkOrderRefId==scope.WorkOrderRefId);
        db.SerialLatestResults.Add(new(){WorkOrderRefId=scope.WorkOrderRefId, ProcessType=process,
            SerialNumber=source.SerialNumber,ProductionResultEventId=source.Id});
        db.WorkOrderProcessSummaries.Add(new(){WorkOrderRefId=scope.WorkOrderRefId,
            ProcessType=ProductionProcesses.AutoInsertMagnetRubber,UpdatedAt=scope.UpdatedAt});
        var extra = Enumerable.Range(1,3).Select(n=>new ProductionResultEvent {
            EventId=Guid.NewGuid(), MachineRefId=source.MachineRefId,WorkOrderRefId=scope.WorkOrderRefId,
            ProcessType=n==3?ProductionProcesses.AutoInsertMagnetRubber:process,
            SerialNumber="MC7-"+n,Result="FAIL",ResultAt=source.ResultAt,ReceivedAt=source.ReceivedAt,AttemptNo=1
        }).ToArray();
        scope.FailAttemptQty=scope.CurrentFailQty=2;
        db.ProductionResultEvents.AddRange(extra);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO mes_delivery(result_id,wo,process,result,state,received_at)
            VALUES ({source.Id},{wo},1,1,1,now()),({extra[0].Id},{wo},1,2,6,now()),({extra[1].Id},{wo},1,2,8,now()),({extra[2].Id},{wo},2,2,1,now());
            """);
        var current = await db.WorkOrderProcessSummaries.AsNoTracking().SingleAsync(s=>s.Id==scope.Id);
        var input = new ManualCloseRequest(process,current.UpdatedAt,"Production stopped");
        async Task<int?> Close(string number,ManualCloseRequest body) =>
            ((IStatusCodeHttpResult)await service.CloseProcessAsync(number,body,admin,notifier,default)).StatusCode;
        if(await service.CloseProcessAsync(wo,input,new ClaimsPrincipal(),notifier,default) is not Microsoft.AspNetCore.Http.HttpResults.ForbidHttpResult ||
            await Close(wo,input with {Note="bad"})!=400 ||
            await Close(wo,input with {ExpectedUpdatedAt=current.UpdatedAt.AddMinutes(-1)})!=409 ||
            await Close("JOB-0",input)!=409) throw new Exception("Manual closure guards failed.");
        if(await Close(wo,input)!=200 || await Close(wo,input)!=409)
            throw new Exception("Manual close must commit only once.");
        var states=await db.Database.SqlQuery<string>($"""
            SELECT mes_delivery_state_name(state) AS "Value" FROM mes_delivery WHERE wo={wo} ORDER BY process,state
            """).ToArrayAsync();
        if(!states.SequenceEqual(["SENT","MANUAL_CANCELLED","MANUAL_CANCELLED","QUEUED"]))
            throw new Exception("Wrong MES states: "+string.Join(",",states));
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery SET state=1 WHERE result_id={source.Id}
            """) != 0) throw new Exception("Cancelled delivery was requeued.");
        var closed = await db.WorkOrderProcessSummaries.AsNoTracking().SingleAsync(s=>s.Id==scope.Id);
        var due = closed.CompletedAt!.Value.AddDays(90);
        if (closed.PurgeAfter != due || (await service.PreviewAsync(default)).DetailScopesDue != 0 ||
            (await service.ArchiveDetailsBatchAsync(scope.Id,default)).Progress ||
            (await At(due.AddSeconds(-1)).ArchiveDetailsBatchAsync(scope.Id,default)).Progress ||
            !await db.ProductionResultEvents.AnyAsync(e=>e.Id==source.Id))
            throw new Exception("Manual closure must preserve details for 90 full days.");
        service = At(due);
        if ((await service.PreviewAsync(default)).DetailScopesDue != 1)
            throw new Exception("Manual completion must be due at day 90.");
        var batch = await service.ArchiveDetailsBatchAsync(scope.Id,default);
        while (batch.Progress && !batch.Finished) batch=await service.ArchiveDetailsBatchAsync(scope.Id,default);
        if (!batch.Finished || !await db.WorkOrderProcessSummaries.AnyAsync(x=>x.Id==scope.Id &&
            x.Status=="ARCHIVED" && x.CompletedBy=="admin-test" && x.CompletionNote==input.Note && x.CurrentPassQty==1) ||
            !await db.WorkOrderProcessSummaries.AnyAsync(x=>x.WorkOrderRefId==scope.WorkOrderRefId &&
                x.ProcessType!=process && x.Status=="ACTIVE") ||
            !await db.ProductionDailySummaries.AnyAsync(x=>x.WorkOrderRefId==scope.WorkOrderRefId && x.Output==1) ||
            await db.ProductionResultEvents.AnyAsync(e=>e.Id==source.Id))
            throw new Exception("Day 90 archive failed: "+batch.BlockedReason);
        Console.WriteLine("PASS: manual close guards, MES cancellation, isolated process and 90-day detail retention.");
    }
}
