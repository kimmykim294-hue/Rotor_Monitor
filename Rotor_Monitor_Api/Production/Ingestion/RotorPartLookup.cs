using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Production.Services;

internal static class RotorPartLookup
{
    private sealed record CatalogEntry(string PartNo, string PartName);

    public static async Task<Dictionary<string,string>> LoadAsync(RotorMonitorDbContext db, long wo,
        CancellationToken token, string? part = null)
    {
        var rows = await db.Database.SqlQuery<CatalogEntry>($"""
            SELECT c.part_no AS "PartNo", c.part_name AS "PartName"
            FROM work_order_part_targets t JOIN part_catalogs c ON c.part_no=t.part_no
            WHERE t.work_order_id={wo} AND t.lookup_status={(short)PartTargetLookupStatus.Ready}
              AND c.source='WO_DETAIL' AND c.part_name IS NOT NULL
              AND ({part}::text IS NULL OR t.part_no={part})
            """).ToListAsync(token);
        return rows.Where(x => RotorPartRules.Classify(x.PartName) != RotorPartKind.Unknown)
            .ToDictionary(x => x.PartNo, x => x.PartName, StringComparer.OrdinalIgnoreCase);
    }

    public static async Task<string?> EffectiveAsync(RotorMonitorDbContext db, ProductionResultEvent entry,
        CancellationToken token)
    {
        if (entry.ProcessType != ProductionProcesses.ActiveBalance || string.IsNullOrWhiteSpace(entry.PartNo))
            return entry.PartName;
        var key = PartTargetProgress.Normalize(entry.PartNo);
        var names = await LoadAsync(db, entry.WorkOrderRefId, token, key);
        return names.TryGetValue(key, out var name) ? name : entry.PartName;
    }

    public static async Task<ProductionWarning[]?> WarningsAsync(RotorMonitorDbContext db,
        ProductionResultEvent entry, CancellationToken token)
    {
        var name = await EffectiveAsync(db, entry, token);
        if (name == null || string.IsNullOrWhiteSpace(entry.PartName) ||
            string.Equals(entry.PartName.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)) return null;
        return [new("PART_NAME_MISMATCH",
            "Machine partName differs from MES WO Detail. Check the machine setup. MES partName is used for rotor routing.",
            entry.PartNo!, entry.PartName, name)];
    }
}
