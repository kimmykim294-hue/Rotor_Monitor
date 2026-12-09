using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using RotorMonitor.Api.Contracts;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace RotorMonitor.Api.Extensions;

public sealed class ProductionResultSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (context.Type != typeof(ProductionResultRequest) || schema.Properties is null ||
            !schema.Properties.TryGetValue("schemaVersion", out var versionSchema) ||
            versionSchema is not OpenApiSchema concreteSchema) return;

        concreteSchema.Example = JsonValue.Create(1);
        concreteSchema.Default = JsonValue.Create(1);
    }
}
