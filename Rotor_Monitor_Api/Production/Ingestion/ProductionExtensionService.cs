using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Production.Services;

public sealed record ExtensionRequest(string WorkOrder, string ProcessType, string PartNo, int AdditionalQty,
    string? MacAddress = null, Guid? RequestId = null, string? Reason = null,
    [property: System.Text.Json.Serialization.JsonPropertyName("loginID")] string? LoginID = null);

public static class ProductionExtensionService
{
    private sealed record Scope(long Id, string Status, int Target, int Pass, int Extra, int Count, string? FirstBy);
    internal sealed record Progress(string WorkOrder, string PartNo, int Target, int Pass, int AdditionalQty,
        int ExtensionCount, int ExtraPass, string Status, int MachineExtraQty, int AdminExtraQty);

    internal static Task<List<Progress>> ReadAsync(RotorMonitorDbContext db, string[] orders, string process, CancellationToken ct)
        => db.Database.SqlQuery<Progress>($"""
            SELECT w."WorkOrderNumber" AS "WorkOrder",p.part_no AS "PartNo",t.plan_qty AS "Target",
                p.current_pass_qty AS "Pass",p.additional_qty AS "AdditionalQty",p.extension_count AS "ExtensionCount",
                CASE WHEN p.extension_count=0 THEN 0 ELSE (SELECT count(*)::int FROM serial_latest_results l
                    JOIN production_result_events e ON e."Id"=l."ProductionResultEventId"
                    WHERE l."WorkOrderRefId"=p.work_order_id AND l."ProcessType"=p.process
                    AND upper(trim(e."PartNo"))=p.part_no AND e.extension_no IS NOT NULL
                    AND e."Result"=1 AND e."Disposition"=1) END AS "ExtraPass",
                approvals."MachineExtraQty", approvals."AdminExtraQty",
                CASE s."Status" WHEN 3 THEN 'ARCHIVED' WHEN 2 THEN 'COMPLETED' ELSE 'ACTIVE' END AS "Status"
            FROM work_order_part_progress p JOIN work_orders w ON w."Id"=p.work_order_id
            JOIN work_order_part_targets t USING(work_order_id,part_no)
            JOIN work_order_process_summaries s ON s."WorkOrderRefId"=p.work_order_id AND s."ProcessType"=p.process
            CROSS JOIN LATERAL (
                SELECT COALESCE(sum(a.additional_qty) FILTER (WHERE a.approved_by_type='MACHINE'),0)::int AS "MachineExtraQty",
                       COALESCE(sum(a.additional_qty) FILTER (WHERE a.approved_by_type='ADMIN'),0)::int AS "AdminExtraQty"
                FROM work_order_production_extensions a
                WHERE a.work_order_id=p.work_order_id AND a.process=p.process AND a.part_no=p.part_no
            ) approvals
            WHERE w."WorkOrderNumber"=ANY({orders}) AND p.process={ProductionProcessValueConverter.ToCode(process)}
                AND t.lookup_status=2 AND t.plan_qty>0 AND (p.extension_count>0 OR p.current_pass_qty>=t.plan_qty)
            ORDER BY p.part_no
            """).ToListAsync(ct);

    public static async Task<IResult> HistoryAsync(string workOrder, string processType, string partNo,
        RotorMonitorDbContext db, CancellationToken ct)
    {
        if (!ProductionProcesses.All.Contains(processType)) return Results.BadRequest();
        return Results.Ok(await db.Database.SqlQuery<History>($"""
            SELECT extension_no AS "ExtensionNo", original_target AS "OriginalTarget",additional_qty AS "AdditionalQty",
                allowed_qty AS "AllowedQty",approved_by_type AS "ApprovedByType",approved_by AS "ApprovedBy",
                approved_at AS "ApprovedAt",reason AS "Reason"
            FROM work_order_production_extensions a JOIN work_orders w ON w."Id"=a.work_order_id
            WHERE w."WorkOrderNumber"={workOrder} AND process={ProductionProcessValueConverter.ToCode(processType)}
                AND part_no={PartTargetProgress.Normalize(partNo)} ORDER BY extension_no DESC
            """).ToArrayAsync(ct));
    }

    private sealed record History(int ExtensionNo,int OriginalTarget,int AdditionalQty,int AllowedQty,
        string ApprovedByType,string ApprovedBy,DateTimeOffset ApprovedAt,string? Reason);

    public static async Task<IResult> ApproveByLoginIdAsync(ExtensionRequest input, RotorMonitorDbContext db, CancellationToken ct)
    {
        var login = input.LoginID?.Trim();
        if (string.IsNullOrEmpty(login) || login.Length > 100)
            return Results.BadRequest(new { error = "loginID is required." });

        var permitted = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM machine_app_settings WHERE id = 1 AND
                ((settings::jsonb -> 'Admin_PERMISSION') @> jsonb_build_array({login}::text)
                 OR (settings::jsonb -> 'Role_PERMISSION') @> jsonb_build_array({login}::text))
            ) AS "Value"
            """).SingleAsync(ct);
        if (!permitted) return Results.StatusCode(StatusCodes.Status403Forbidden);

        return await ApproveAsync(input with { RequestId = input.RequestId ?? Guid.NewGuid() },
            login, db, ct, requireMachine: true);
    }

    public static async Task<IResult> ApproveAsync(ExtensionRequest input, string? admin, RotorMonitorDbContext db, CancellationToken ct, bool requireMachine = false)
    {
        var machine = MachineRegistrationService.NormalizeMacAddress(input.MacAddress);
        if ((admin == null || requireMachine) && machine == null)
            return Results.BadRequest(new { error = "macAddress must contain 12 hexadecimal digits, for example 001A2B3C4D5E." });
        var wo = input.WorkOrder?.Trim();
        var process = input.ProcessType?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(wo) || string.IsNullOrWhiteSpace(input.PartNo) || process == null ||
            !ProductionProcesses.All.Contains(process) || input.AdditionalQty <= 0 || input.RequestId == Guid.Empty ||
            (admin != null && (string.IsNullOrWhiteSpace(admin) || input.RequestId == null || string.IsNullOrWhiteSpace(input.Reason))))
            return Results.BadRequest(new { error = "Invalid scope, quantity or admin approval details." });
        var part = PartTargetProgress.Normalize(input.PartNo);
        var code = ProductionProcessValueConverter.ToCode(process);
        var requestId = input.RequestId ?? Guid.NewGuid();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ProductionConcurrency.LockWorkOrderAsync(db, wo, ct);
        var row = await db.Database.SqlQuery<Scope>($"""
            SELECT w."Id",CASE s."Status" WHEN 3 THEN 'ARCHIVED' WHEN 2 THEN 'COMPLETED' ELSE 'ACTIVE' END AS "Status",
                t.plan_qty AS "Target",p.current_pass_qty AS "Pass",p.additional_qty AS "Extra",p.extension_count AS "Count",
                a.approved_by AS "FirstBy"
            FROM work_orders w JOIN work_order_part_progress p ON p.work_order_id=w."Id"
            JOIN work_order_part_targets t USING(work_order_id,part_no)
            JOIN work_order_process_summaries s ON s."WorkOrderRefId"=w."Id" AND s."ProcessType"=p.process
            LEFT JOIN work_order_production_extensions a ON a.work_order_id=w."Id" AND a.process=p.process
                AND a.part_no=p.part_no AND a.extension_no=1
            WHERE w."WorkOrderNumber"={wo} AND p.process={code} AND p.part_no={part}
                AND t.lookup_status=2 AND t.plan_qty>0 AND s."DetailRetentionStartedAt" IS NULL
                AND s."CompletionSource" IS DISTINCT FROM {CompletionSourceValueConverter.ToCode("MANUAL")}
            FOR UPDATE OF p,s,t
            """).SingleOrDefaultAsync(ct);
        if (row == null || row.Status=="ARCHIVED")
            return Results.Conflict(new { error = "No eligible part target or production history already archived." });
        var allowed = checked(row.Target + row.Extra);
        var remaining = Math.Max(0,allowed-row.Pass);
        if (admin == null && row.Count > 0)
            return Results.Conflict(new { success=false, code="EXTENSION_ALREADY_EXISTS",
                message=$"Production quantity has already been extended by {row.Extra} pcs.",
                originalTarget=row.Target,additionalQty=row.Extra,allowedQty=allowed,currentPassQty=row.Pass,
                remainingQty=remaining,extendedBy=row.FirstBy,canContinueProduction=remaining>0 && row.Status=="ACTIVE",
                adminRequired=remaining==0 });
        if (remaining>0 || (admin != null && row.Count==0))
            return Results.Conflict(new { error="Finish the current allocation first. The first extension is requested by the machine.",remainingQty=remaining });
        if (input.AdditionalQty>int.MaxValue-allowed || row.Pass>allowed)
            return Results.Conflict(new { error="Check the requested quantity and existing production count." });
        if ((admin == null || requireMachine) && !await db.ProductionResultEvents.AnyAsync(e => e.WorkOrderRefId==row.Id &&
            e.ProcessType==process && e.Machine!.MachineId==machine && e.Disposition=="PRODUCTION" &&
            e.PartNo!=null && e.PartNo.Trim().ToUpper()==part,ct))
            return Results.Conflict(new { error="No production history for this macAddress, work order, process and part." });
        var actor = admin ?? machine!;
        var kind = admin==null ? "MACHINE" : "ADMIN";
        var extra = row.Extra+input.AdditionalQty;
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO work_order_production_extensions(work_order_id,process,part_no,extension_no,original_target,
                additional_qty,allowed_qty,approved_by_type,approved_by,reason,request_id)
            VALUES ({row.Id},{code},{part},{row.Count+1},{row.Target},{input.AdditionalQty},{row.Target+extra},
                {kind},{actor},{input.Reason?.Trim()},{requestId}) ON CONFLICT DO NOTHING
            """,ct);
        if (inserted!=1) return Results.Conflict(new { error="This extension request was already recorded." });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE work_order_part_progress SET extension_count=extension_count+1,additional_qty={extra},updated_at=now()
            WHERE work_order_id={row.Id} AND process={code} AND part_no={part};
            UPDATE work_order_process_summaries SET "Status"=1,"CompletedAt"=NULL,"PurgeAfter"=NULL,
                "CompletionSource"=NULL,"CompletedBy"=NULL,"CompletionNote"=NULL,mes_retention_delay=NULL,"UpdatedAt"=now()
            WHERE "WorkOrderRefId"={row.Id} AND "ProcessType"={code};
            UPDATE work_orders SET "Status"=1,"CompletedAt"=NULL,"PurgeAfter"=NULL,"UpdatedAt"=now()
            WHERE "Id"={row.Id} AND "Status"=2 AND {code}=1
            """,ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { success=true,code="EXTENSION_APPROVED",extensionNo=row.Count+1,
            originalTarget=row.Target,additionalQty=extra,allowedQty=row.Target+extra,currentPassQty=row.Pass,
            remainingQty=input.AdditionalQty,canContinueProduction=true,requestId });
    }
}
