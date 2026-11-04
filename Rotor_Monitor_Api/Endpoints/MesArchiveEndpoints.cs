using Microsoft.AspNetCore.Mvc;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Services;

namespace RotorMonitor.Api.Endpoints;

public static class MesArchiveEndpoints
{
    public static RouteGroupBuilder MapMesArchiveEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/mes-session/login", LoginAsync).WithTags("MES Archive");
        group.MapGet("/mes-session", Status).WithTags("MES Archive");
        group.MapDelete("/mes-session", Logout).WithTags("MES Archive");
        group.MapGet("/work-orders/{workOrder}/mes-archive/scope", ScopeAsync).WithTags("MES Archive");
        group.MapPost("/work-orders/{workOrder}/mes-archive/search", SearchAsync).WithTags("MES Archive");
        return group;
    }

    private static async Task<IResult> LoginAsync([FromBody] MesLoginRequest request, HttpContext context,
        MesArchiveService service, CancellationToken cancellationToken) =>
        Results.Ok(await service.LoginAsync(request, context, cancellationToken));

    private static IResult Status(HttpContext context, MesArchiveService service) => Results.Ok(service.GetSessionStatus(context));
    private static IResult Logout(HttpContext context, MesArchiveService service) { service.Logout(context); return Results.NoContent(); }

    private static async Task<IResult> ScopeAsync(string workOrder, MesArchiveService service, CancellationToken cancellationToken)
    {
        var result = await service.GetScopeAsync(workOrder, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }

    private static async Task<IResult> SearchAsync(string workOrder, [FromBody] MesArchiveSearchRequest request,
        HttpContext context, MesArchiveService service, CancellationToken cancellationToken) =>
        Results.Ok(await service.SearchAsync(workOrder, request, context, cancellationToken));
}
