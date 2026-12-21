using RotorMonitor.Api.MES.Services;
using Microsoft.AspNetCore.Mvc;
using RotorMonitor.Api.Contracts;


namespace RotorMonitor.Api.Endpoints;

public static class MesArchiveEndpoints
{
    public static RouteGroupBuilder MapMesArchiveEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/mes-session", Status).WithTags("MES Archive");
        group.MapDelete("/mes-session", Logout).WithTags("MES Archive");
        group.MapGet("/work-orders/{workOrder}/mes-archive/scope", ScopeAsync).WithTags("MES Archive");
        group.MapPost("/work-orders/{workOrder}/mes-archive/search", SearchAsync)
            .WithRequestTimeout("batch")
            .WithTags("MES Archive");
        return group;
    }

    private static async Task<IResult> Status(HttpContext context, MesArchiveService service, CancellationToken token) =>
        Results.Ok(await service.GetSessionStatusAsync(context, token));
    private static async Task<IResult> Logout(HttpContext context, MesArchiveService service, CancellationToken token)
    { await service.LogoutAsync(context, token); return Results.NoContent(); }

    private static async Task<IResult> ScopeAsync(string workOrder, MesArchiveService service, CancellationToken cancellationToken)
    {
        var result = await service.GetScopeAsync(workOrder, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> SearchAsync(string workOrder, [FromBody] MesArchiveSearchRequest request,
        HttpContext context, MesArchiveService service, CancellationToken cancellationToken) =>
        Results.Ok(await service.SearchAsync(workOrder, request, context, cancellationToken));
}
