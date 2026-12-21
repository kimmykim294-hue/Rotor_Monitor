using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.MES.Services;

public sealed record VerifiedRotorHistory(string WorkOrder, string FrontPartNo, string RearPartNo,
    string[] FrontBarcodes, string[] RearBarcodes);

public sealed class RotorQuotaService(RotorMonitorDbContext db)
{
    public async Task InitializeAsync(VerifiedRotorHistory history, int plan, int frontPlan, int rearPlan,
        string actor, CancellationToken token, string[]? unidentified = null, int mesTotal = 0)
    {
        if (history.FrontBarcodes is null || history.RearBarcodes is null || plan <= 0 || frontPlan <= 0 || rearPlan <= 0)
            throw new ModelProfileException("Verified plans and both barcode lists are required.", 400);
        unidentified ??= [];
        var estimate = RotorPartRules.EstimateSharedBaseline(history.FrontBarcodes.Length,
            history.RearBarcodes.Length, unidentified.Length, mesTotal);
        var rows = history.FrontBarcodes.Select(x => (Barcode: x?.Trim(), Side: "F"))
            .Concat(history.RearBarcodes.Select(x => (Barcode: x?.Trim(), Side: "R")))
            .Concat(unidentified.Select(x => (Barcode: x?.Trim(), Side: "U"))).ToArray();
        if (rows.Any(x => string.IsNullOrWhiteSpace(x.Barcode)) ||
            rows.Select(x => x.Barcode).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Length)
            throw new ModelProfileException("Verified history contains an empty or duplicate barcode.", 400);
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO rotor_quota(wo,plan,front_plan,rear_plan,verified_by,estimated_front,estimated_rear)
            VALUES ({history.WorkOrder},{plan},{frontPlan},{rearPlan},{actor},{estimate.Front},{estimate.Rear}) ON CONFLICT DO NOTHING
            """, token);
        if (inserted == 0) throw new ModelProfileException("Starting history already exists for this WO.", 409);
        if (rows.Length > 0)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO rotor_quota_piece(wo,barcode,side,state)
                SELECT {history.WorkOrder},barcode,side,'history'
                FROM unnest({rows.Select(x => x.Barcode!).ToArray()}::text[],{rows.Select(x => x.Side).ToArray()}::text[]) AS h(barcode,side)
                """, token);
        await tx.CommitAsync(token);
    }

    public async Task ReserveAsync(string wo, string barcode, RotorPartKind kind, CancellationToken token, string? extensionPart = null)
    {
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var plan = (await db.Database.SqlQuery<QuotaPlan>($"""
            SELECT plan AS "Total", front_plan AS "Front", rear_plan AS "Rear",
                   estimated_front AS "EstimatedFront", estimated_rear AS "EstimatedRear"
            FROM rotor_quota WHERE wo = {wo} FOR UPDATE
            """).ToListAsync(token)).SingleOrDefault()
            ?? throw new ModelProfileException("Needs review: verify the WO plan and starting F/R history before sending.", 409);
        var counts = await db.Database.SqlQuery<SideCount>($"""
            SELECT side AS "Side", count(*) AS "Quantity" FROM rotor_quota_piece
            WHERE wo = {wo} AND state <> 'full' GROUP BY side
            """).ToListAsync(token);
        var isFront = kind == RotorPartKind.Front;
        // U rows protect original barcodes. Their quantity is already in the estimates.
        var front = plan.EstimatedFront + (counts.SingleOrDefault(x => x.Side == "F")?.Quantity ?? 0);
        var rear = plan.EstimatedRear + (counts.SingleOrDefault(x => x.Side == "R")?.Quantity ?? 0);
        var extra = extensionPart == null ? 0 : await db.Database.SqlQuery<int>($"""
            SELECT additional_qty AS "Value" FROM work_order_part_progress p JOIN work_orders w ON w."Id"=p.work_order_id
            WHERE w."WorkOrderNumber"={wo} AND p.process=1 AND p.part_no={PartTargetProgress.Normalize(extensionPart)}
            """).SingleOrDefaultAsync(token);
        var sideLimit = Math.Min(isFront ? plan.Front : plan.Rear,(plan.Total+1L)/2);
        var extended = extra>0 && front+rear < (long)plan.Total+extra && (isFront ? front : rear)<sideLimit+extra;
        if (!extended && !RotorPartRules.HasSharedQuota(plan.Total, isFront ? plan.Front : plan.Rear, kind, front, rear))
            throw new ModelProfileException($"Shared Twin quota reached. F {front}, R {rear}, WO target {plan.Total}. " +
                $"Estimated portion: F {plan.EstimatedFront}, R {plan.EstimatedRear}.", 409);
        var side = isFront ? "F" : "R";
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO rotor_quota_piece (wo,barcode,side,state) VALUES ({wo},{barcode},{side},'reserved')
            ON CONFLICT (wo,barcode) DO UPDATE SET state='reserved'
            WHERE rotor_quota_piece.state='full' AND rotor_quota_piece.side=EXCLUDED.side
            """, token);
        if (changed != 1) throw new ModelProfileException("This barcode already has a delivery or reservation.", 409);
        await tx.CommitAsync(token);
    }

    public Task FinishAsync(string wo, string barcode, string state) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE rotor_quota_piece SET state={state} WHERE wo={wo} AND barcode={barcode} AND state IN ('reserved','unknown')
            """);

    private sealed record QuotaPlan(int Total, int Front, int Rear, int EstimatedFront, int EstimatedRear);
    private sealed record SideCount(string Side, long Quantity);
}
