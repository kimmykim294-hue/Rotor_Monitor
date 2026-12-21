using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Contracts;

namespace RotorMonitor.Api.MES.Services;

public sealed partial class WorkOrderDeliveryPlanService
{
    internal Task<string?> ParentGroupAsync(string wo, string process, long id, CancellationToken token) =>
        db.Database.SqlQuery<string>($"""
            SELECT parent.destination->>'Group' AS "Value" FROM mes_delivery parent
            WHERE parent.wo={wo} AND parent.process={ProductionProcessValueConverter.ToCode(process)}
              AND parent.destination->>'ReviewProbeId'={id.ToString()}
            """).SingleOrDefaultAsync(token);

    private static bool RecordedPass(MesTestDataRow[] rows, ProductionResultEvent original, Route first)
    {
        static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
        var hits = rows.Where(x => Same(x.SerialNumber, original.SerialNumber)).ToArray();
        return original.Result == "PASS" && hits.Length == 1 && Same(hits[0].WorkOrder, original.WorkOrderRecord!.WorkOrderNumber)
            && Same(hits[0].GroupName, first.Group) && Same(hits[0].StationName, first.Station)
            && Same(hits[0].LineName, original.LineName) && Same(hits[0].Result, original.Result)
            && Same(hits[0].ModelName, original.WorkOrderRecord.Model)
            && (string.IsNullOrWhiteSpace(hits[0].PartNo) || Same(hits[0].PartNo, original.PartNo));
    }

}
