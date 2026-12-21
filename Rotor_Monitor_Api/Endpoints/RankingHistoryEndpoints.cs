using RotorMonitor.Api.Monitoring.Services;
﻿using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Extensions;

using System.Security.Claims;

namespace RotorMonitor.Api.Endpoints;

public static class RankingHistoryEndpoints
{
    public sealed record Correction(string Reason);

    public static void MapRankingHistory(this RouteGroupBuilder group)
    {
        foreach (var summary in new[] { false, true })
            group.MapGet(summary ? "/ranking-summary" : "/ranking-history",
                async (MonthlyRankingService service, int year, string processType, int? top, CancellationToken ct) =>
                {
                    var process = processType.Trim().ToUpperInvariant();
                    if (!Valid(process, year, 1) || top is < 1 or > 100)
                        return Results.BadRequest(new { error = "Invalid processType, year or top." });
                    return Results.Ok(await service.ReadAsync(process, year, top ?? 4, summary, ct));
                });

        var admin = group.MapGroup("/ranking-history/{processType}/{year:int}/{month:int}")
            .RequireAuthorization(p => p.RequireAuthenticatedUser().RequireAssertion(c => AdminAccess.IsAdmin(c.User)));
        admin.MapGet("/audit", async (MonthlyRankingService service, string processType, int year, int month, CancellationToken ct) =>
            Valid(processType, year, month)
                ? Results.Ok(await service.AuditAsync(processType, new DateOnly(year,month,1), ct))
                : Results.BadRequest());
        admin.MapPost("/rebuild", async (MonthlyRankingService service, ClaimsPrincipal user, string processType,
            int year, int month, Correction input, CancellationToken ct) =>
        {
            var actor = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub") ?? user.Identity?.Name;
            if (string.IsNullOrWhiteSpace(actor)) return Results.Forbid();
            if (!Valid(processType, year, month) || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 500)
                return Results.BadRequest();
            return await service.CloseAsync(processType, new DateOnly(year,month,1), actor, input.Reason.Trim(), ct)
                ? Results.NoContent()
                : Results.Conflict(new { error = "Month is busy, incomplete, or outside the safe rebuild window." });
        });
    }

    private static bool Valid(string process, int year, int month) =>
        ProductionProcesses.All.Contains(process) && year is >= 2000 and <= 9998 && month is >= 1 and <= 12;
}
