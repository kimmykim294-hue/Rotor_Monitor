namespace RotorMonitor.Api.Extensions;

public sealed class OptionalBearerEndpointFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var authorization = context.HttpContext.Request.Headers.Authorization;
        if (!string.IsNullOrWhiteSpace(authorization) &&
            context.HttpContext.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();

        return await next(context);
    }
}
