using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Api.Http;

// Describe the extensions added to every runtime problem by ApiExceptionHandler.
public sealed class OpenApiProblemTransformer : IOpenApiSchemaTransformer
{
    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (typeof(ProblemDetails).IsAssignableFrom(context.JsonTypeInfo.Type))
        {
            schema.Properties ??= new Dictionary<string, IOpenApiSchema>();
            schema.Required ??= new HashSet<string>();
            foreach (var name in new[] { "code", "traceId" })
            {
                schema.Properties[name] = new OpenApiSchema { Type = JsonSchemaType.String };
                schema.Required.Add(name);
            }
        }
        return Task.CompletedTask;
    }
}
