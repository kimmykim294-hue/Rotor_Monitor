using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Endpoints;

public static class ProductionIssueEndpoints
{
    public static RouteGroupBuilder MapProductionIssueEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/production-issues", ListAsync).WithTags("Production Issues");
        group.MapGet("/production-issues/{id:long}", GetAsync).WithTags("Production Issues");
        group.MapGet("/production-issues/{id:long}/actions", ActionsAsync).WithTags("Production Issues");
        group.MapPost("/production-issues/{id:long}/acknowledge", AcknowledgeAsync).WithTags("Production Issues");
        group.MapPost("/production-issues/{id:long}/resolve", ResolveAsync).WithTags("Production Issues");
        return group;
    }

    private static async Task<IResult> ListAsync([FromQuery] bool includeResolved,
        [FromQuery] int page, [FromQuery] string? cursor, [FromQuery] string? processType,
        RotorMonitorDbContext db, CancellationToken cancellationToken)
    {
        if (page < 1) page = 1;
        var query = db.ProductionIssues.AsNoTracking();
        if(processType is not null) {
            if(!ProductionProcesses.All.Contains(processType))return Results.BadRequest(new{error="Unsupported process."});
            query=query.Where(x=>x.ProcessType==processType || (x.ProcessType==null && db.Machines.Any(m=>m.MachineId==x.MachineId&&m.ProcessType==processType)));
        }
        if (!includeResolved) query = query.Where(x => x.ActiveKey != null);
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            if (!TryDecodeCursor(cursor, out var at, out var id))
                return Results.BadRequest(new { error = "Invalid issue cursor." });
            query = query.Where(x => x.LastSeenAt < at || (x.LastSeenAt == at && x.Id < id));
        }
        var items = await query.OrderByDescending(x => x.LastSeenAt)
            .ThenByDescending(x => x.Id).Take(51).ToListAsync(cancellationToken);
        var hasMore = items.Count > 50;
        if (hasMore) items.RemoveAt(50);
        var last = items.LastOrDefault();
        var nextCursor = hasMore && last is not null ? EncodeCursor(last.LastSeenAt, last.Id) : null;
        return Results.Ok(new { page, pageSize = 50, hasMore, nextCursor, items });
    }

    private static string EncodeCursor(DateTimeOffset at, long id) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{at.UtcTicks}:{id}"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryDecodeCursor(string value, out DateTimeOffset at, out long id)
    {
        at = default; id = 0;
        try
        {
            var normalized = value.Replace('-', '+').Replace('_', '/');
            normalized += new string('=', (4 - normalized.Length % 4) % 4);
            var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(normalized)).Split(':');
            return parts.Length == 2 && long.TryParse(parts[0], out var ticks) &&
                   long.TryParse(parts[1], out id) &&
                   (at = new DateTimeOffset(ticks, TimeSpan.Zero)) != default;
        }
        catch { return false; }
    }

    private static async Task<IResult> GetAsync(long id, RotorMonitorDbContext db,
        CancellationToken cancellationToken)
    {
        var issue = await db.ProductionIssues.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        return issue is null ? Results.NotFound() : Results.Ok(issue);
    }

    private static async Task<IResult> ActionsAsync(long id, RotorMonitorDbContext db,
        CancellationToken cancellationToken)
    {
        var items = await db.ProductionIssueActions.AsNoTracking()
            .Where(x => x.ProductionIssueId == id)
            .OrderByDescending(x => x.At).ThenByDescending(x => x.Id)
            .Take(50).ToListAsync(cancellationToken);
        return Results.Ok(items);
    }

    private static async Task<IResult> AcknowledgeAsync(long id, [FromBody] AcknowledgeRequest request, ClaimsPrincipal user,
        RotorMonitorDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var actor = user.Identity?.Name ?? user.FindFirst("sub")?.Value;
        if (string.IsNullOrWhiteSpace(actor)) return Results.Forbid();
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if(!await LockIssueAsync(db,id,cancellationToken))return Results.NotFound();
        var changed = await db.ProductionIssues
            .Where(x => x.Id == id && x.Status == "OPEN" && x.ActiveKey != null &&
                x.LastSeenAt == request.LastSeenAt)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "ACKNOWLEDGED")
                .SetProperty(x => x.AcknowledgedAt, now)
                .SetProperty(x => x.AcknowledgedBy, actor), cancellationToken);
        if (changed == 0) return Results.Conflict(new { error = "Issue changed since it was displayed. Refresh before acknowledging." });
        db.ProductionIssueActions.Add(new ProductionIssueAction
        {
            ProductionIssueId = id,
            At = now,
            Action = "ACKNOWLEDGED",
            Actor = actor
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Ok(await db.ProductionIssues.AsNoTracking()
            .SingleAsync(x => x.Id == id, cancellationToken));
    }

    private static async Task<IResult> ResolveAsync(long id, [FromBody] ManualResolutionRequest request,
        ClaimsPrincipal user, RotorMonitorDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var actor = user.Identity?.Name ?? user.FindFirst("sub")?.Value;
        if (string.IsNullOrWhiteSpace(actor)) return Results.Forbid();
        var workOrder = request.CorrectedWorkOrder?.Trim();
        var note = request.Note?.Trim();
        if (string.IsNullOrWhiteSpace(workOrder) || string.IsNullOrWhiteSpace(note) || note.Length < 8 ||
            workOrder.Length > 100 || note.Length > 1000)
            return Results.BadRequest(new { error = "Corrected work order and a note of 8–1000 characters are required." });
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if(!await LockIssueAsync(db,id,cancellationToken))return Results.NotFound();
        var issue = await db.ProductionIssues.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.ActiveKey != null, cancellationToken);
        if (issue is null) return Results.Conflict(new { error = "Issue is already resolved or does not exist." });
        if (issue.WorkOrder == workOrder)
            return Results.BadRequest(new { error = "Corrected WO must differ from the rejected WO." });
        var confirmed = await db.ProductionResultEvents.AsNoTracking().AnyAsync(x =>
            x.Machine!.MachineId == issue.MachineId && x.WorkOrderRecord!.WorkOrderNumber == workOrder &&
            (issue.ProcessType==null || x.ProcessType==issue.ProcessType) &&
            x.Disposition == "PRODUCTION" && x.ResultAt > issue.LastResultAt,
            cancellationToken);
        if (!confirmed)
            return Results.Conflict(new { error = "No accepted result from this machine under the corrected WO was found after the rejection." });
        var correctedWorkOrderRefId = await db.WorkOrders.Where(x => x.WorkOrderNumber == workOrder)
            .Select(x => (long?)x.Id).SingleOrDefaultAsync(cancellationToken);
        if (correctedWorkOrderRefId is null)
            return Results.Conflict(new { error = "Corrected work order is not registered." });
        var now = clock.GetUtcNow();
        var changed = await db.ProductionIssues
            .Where(x => x.Id == id && x.ActiveKey != null && x.LastSeenAt == issue.LastSeenAt)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "RESOLVED")
                .SetProperty(x => x.ActiveKey, (string?)null)
                .SetProperty(x => x.CorrectionWorkOrder, workOrder)
                .SetProperty(x => x.CorrectionWorkOrderRefId, correctedWorkOrderRefId)
                .SetProperty(x => x.ResolvedAt, now)
                .SetProperty(x => x.ResolvedBy, actor)
                .SetProperty(x => x.ResolutionNote, note), cancellationToken);
        if (changed == 0) return Results.Conflict(new { error = "Issue is resolved, missing, or the corrected WO equals the old WO." });
        db.ProductionIssueActions.Add(new ProductionIssueAction
        {
            ProductionIssueId = id,
            At = now,
            Action = "MANUALLY_RESOLVED",
            Actor = actor,
            WorkOrder = workOrder,
            WorkOrderRefId = correctedWorkOrderRefId,
            Note = note
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Ok(await db.ProductionIssues.AsNoTracking()
            .SingleAsync(x => x.Id == id, cancellationToken));
    }

    public sealed record ManualResolutionRequest(string? CorrectedWorkOrder, string? Note);
    private static async Task<bool> LockIssueAsync(RotorMonitorDbContext db,long id,CancellationToken ct) {
        var machineId=await db.ProductionIssues.AsNoTracking().Where(x=>x.Id==id).Select(x=>x.MachineId).SingleOrDefaultAsync(ct);
        if(machineId==null)return false;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(741902, hashtext({machineId}))",ct);
        return true;
    }
    public sealed record AcknowledgeRequest(DateTimeOffset LastSeenAt);
}
