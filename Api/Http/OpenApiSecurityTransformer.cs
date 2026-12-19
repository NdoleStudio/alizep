using Api.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Api.Http;

public sealed class OpenApiSecurityTransformer : IOpenApiDocumentTransformer
{
    // Public document name; the accepted runtime scheme remains unchanged.
    private const string ClerkBearer = "ClerkBearer";

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[ClerkBearer] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
            Description = "Clerk v2 browser session JWT."
        };
        document.Components.SecuritySchemes[AuthConstants.ApiKeyScheme] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = "X-Api-Key",
            Description = "Organisation-scoped integration key. Do not combine with Authorization."
        };
        foreach (var description in context.DescriptionGroups.SelectMany(group => group.Items))
        {
            var metadata = description.ActionDescriptor.EndpointMetadata;
            if (!metadata.OfType<IAuthorizeData>().Any() || metadata.OfType<IAllowAnonymous>().Any())
                continue;
            var name = metadata.OfType<IEndpointNameMetadata>().FirstOrDefault()?.EndpointName;
            var operation = document.Paths.Values.SelectMany(item =>
                    item.Operations?.Values ?? Enumerable.Empty<OpenApiOperation>())
                .FirstOrDefault(operation => name is not null && operation.OperationId == name);
            if (operation is not null)
            {
                operation.Security = [new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference(ClerkBearer, document)] = []
                }];
                var policies = metadata.OfType<IAuthorizeData>().Select(x => x.Policy).ToArray();
                if (!policies.Contains(AuthConstants.ClerkUser) && !policies.Contains(AuthConstants.ClerkAdmin)
                    && policies.Any(x => x is AuthConstants.FinancialRead or AuthConstants.FinancialWrite))
                    operation.Security.Add(new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference(AuthConstants.ApiKeyScheme, document)] = []
                    });
            }
        }
        return Task.CompletedTask;
    }
}
