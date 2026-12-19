using System.Text.Encodings.Web;
using Api.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Api.ApiKeys;

public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Api-Key", out var values))
            return AuthenticateResult.NoResult();
        if (values.Count != 1 || !ApiKeyMaterial.TryReadId(values[0]!, out _))
            return AuthenticateResult.Fail("Invalid API key.");
        var principal = await Context.RequestServices.GetRequiredService<ApiKeyService>()
            .AuthenticateAsync(values[0]!, Context.RequestAborted);
        return principal is null ? AuthenticateResult.Fail("Invalid API key.")
            : AuthenticateResult.Success(new AuthenticationTicket(principal, AuthConstants.ApiKeyScheme));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = AuthConstants.ApiKeyScheme;
        return Results.Problem(statusCode: 401, title: "Authentication required",
            extensions: new Dictionary<string, object?> { ["code"] = "unauthenticated" }).ExecuteAsync(Context);
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        Results.Problem(statusCode: 403, title: "Access denied",
            extensions: new Dictionary<string, object?> { ["code"] = "forbidden" }).ExecuteAsync(Context);
}
