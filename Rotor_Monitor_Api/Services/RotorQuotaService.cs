using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Services;

public sealed record VerifiedRotorHistory(string WorkOrder, string FrontPartNo, string RearPartNo,
    string[] FrontBarcodes, string[] RearBarcodes);

public sealed class RotorQuotaService(RotorMonitorDbContext db)
{
    public async Task InitializeAsync(VerifiedRotorHistory history, int plan, int frontPlan, int rearPlan,
        string actor, CancellationToken token)
    {
        if (history.FrontBarcodes is null || history.RearBarcodes is null || plan <= 0 || frontPlan <= 0 || rearPlan <= 0)
            throw new ModelProfileException("Verified plans and both barcode lists are required.", 400);
        var rows = history.FrontBarcodes.Select(x => (Barcode: x?.Trim(), Side: "F"))
            .Concat(history.RearBarcodes.Select(x => (Barcode: x?.Trim(), Side: "R"))).ToArray();
        if (rows.Any(x => string.IsNullOrWhiteSpace(x.Barcode)) ||
            rows.Select(x => x.Barcode).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rows.Length)
            throw new ModelProfileException("Verified history contains an empty or duplicate barcode.", 400);
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO rotor_quota(wo,plan,front_plan,rear_plan,verified_by)
            VALUES ({history.WorkOrder},{plan},{frontPlan},{rearPlan},{actor}) ON CONFLICT DO NOTHING
            """, token);
        if (inserted == 0) throw new ModelProfileException("Starting history already exists for this WO.", 409);
        foreach (var row in rows)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO rotor_quota_piece(wo,barcode,side,state)
                VALUES ({history.WorkOrder},{row.Barcode},{row.Side},'history')
                """, token);
        await tx.CommitAsync(token);
    }

    public async Task ReserveAsync(string wo, string barcode, RotorPartKind kind, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(token);
        var plan = (await db.Database.SqlQuery<QuotaPlan>($"""
            SELECT plan AS "Total", front_plan AS "Front", rear_plan AS "Rear"
            FROM rotor_quota WHERE wo = {wo} FOR UPDATE
            """).ToListAsync(token)).SingleOrDefault()
            ?? throw new ModelProfileException("Needs review: verify the WO plan and starting F/R history before sending.", 409);
        var counts = await db.Database.SqlQuery<SideCount>($"""
            SELECT side AS "Side", count(*) AS "Quantity" FROM rotor_quota_piece
            WHERE wo = {wo} AND state <> 'full' GROUP BY side
            """).ToListAsync(token);
        var isFront = kind == RotorPartKind.Front;
        if (!RotorPartRules.HasSharedQuota(plan.Total, isFront ? plan.Front : plan.Rear, kind,
            counts.SingleOrDefault(x => x.Side == "F")?.Quantity ?? 0,
            counts.SingleOrDefault(x => x.Side == "R")?.Quantity ?? 0))
            throw new ModelProfileException("The WO or part quota has been reached.", 409);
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

    private sealed record QuotaPlan(int Total, int Front, int Rear);
    private sealed record SideCount(string Side, long Quantity);
}
