using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Api.Identity;

public static class ClerkAuthentication
{
    public static IServiceCollection AddClerkAuthentication(this IServiceCollection services)
    {
        services.AddOptions<ClerkOptions>().BindConfiguration("Clerk")
            .Validate(o => ClerkOptions.IsHttpsIssuer(o.Issuer), "Clerk:Issuer must be an HTTPS issuer origin.")
            .Validate(o => o.AuthorizedParties.Length > 0 && o.AuthorizedParties.All(ClerkOptions.IsOrigin),
                "Clerk:AuthorizedParties must contain exact HTTP(S) frontend origins.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.BackendSecret), "Clerk:BackendSecret is required.")
            .Validate(o => ClerkOptions.IsBackendApiUrl(o.BackendApiUrl),
                "Clerk:BackendApiUrl must be an HTTPS base URL ending in / without credentials, query or fragment.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.WebhookSecret), "Clerk:WebhookSecret is required.")
            .ValidateOnStart();
        services.AddAuthentication(AuthConstants.ClerkScheme).AddJwtBearer(AuthConstants.ClerkScheme, _ => { });
        services.AddOptions<JwtBearerOptions>(AuthConstants.ClerkScheme)
            .Configure<IOptions<ClerkOptions>>((options, configured) =>
            {
                var clerk = configured.Value;
                options.MapInboundClaims = false;
                options.IncludeErrorDetails = false;
                options.RefreshOnIssuerKeyNotFound = true;
                options.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                    clerk.Issuer.TrimEnd('/') + "/.well-known/jwks.json",
                    new ClerkJwksRetriever(clerk.Issuer),
                    new HttpDocumentRetriever { RequireHttps = true });
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    AuthenticationType = AuthConstants.ClerkScheme,
                    ValidateIssuer = true,
                    ValidIssuer = clerk.Issuer,
                    ValidateIssuerSigningKey = true,
                    RequireSignedTokens = true,
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    // Default Clerk session JWTs use azp, not a required aud.
                    ValidateAudience = false,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    ClockSkew = TimeSpan.FromSeconds(5),
                    IncludeTokenOnFailedValidation = false,
                    LogValidationExceptions = false
                };
                options.Events = new JwtBearerEvents
                {
                    OnAuthenticationFailed = context =>
                    {
                        context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                            .CreateLogger("Api.Identity.ClerkAuthentication")
                            .LogWarning("Clerk session validation failed; trace {TraceId}.",
                                context.HttpContext.TraceIdentifier);
                        return Task.CompletedTask;
                    },
                    OnTokenValidated = context => ValidateSession(context, clerk),
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        context.Response.Headers.WWWAuthenticate = "Bearer";
                        await Results.Problem(statusCode: 401, title: "Authentication required",
                            extensions: new Dictionary<string, object?> { ["code"] = "unauthenticated" })
                            .ExecuteAsync(context.HttpContext);
                    },
                    OnForbidden = context => Results.Problem(statusCode: 403, title: "Access denied",
                        extensions: new Dictionary<string, object?> { ["code"] = "forbidden" })
                        .ExecuteAsync(context.HttpContext)
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(AuthConstants.ClerkUser, p => p.AddAuthenticationSchemes(AuthConstants.ClerkScheme)
                .RequireAuthenticatedUser().RequireAssertion(c => c.User.Identities.Any(IsClerk)))
            .AddPolicy(AuthConstants.ClerkAdmin, p => p.AddAuthenticationSchemes(AuthConstants.ClerkScheme)
                .RequireAuthenticatedUser().RequireAssertion(c => HasClerkRole(c.User, "admin")))
            .AddPolicy(AuthConstants.FinancialRead, p => p.RequireAuthenticatedUser().RequireAssertion(c =>
                HasClerkRole(c.User, "admin", "member") || HasKeyScope(c.User, "financial:read")))
            .AddPolicy(AuthConstants.FinancialWrite, p => p.RequireAuthenticatedUser().RequireAssertion(c =>
                HasClerkRole(c.User, "admin") || HasKeyScope(c.User, "financial:write")));
        return services;
    }

    private static bool IsClerk(ClaimsIdentity identity) =>
        identity.IsAuthenticated && identity.AuthenticationType == AuthConstants.ClerkScheme;

    private static bool HasClerkRole(ClaimsPrincipal user, params string[] roles) =>
        user.Identities.Any(identity => IsClerk(identity)
            && identity.Claims.Any(claim => claim.Type == AuthConstants.RoleClaim && roles.Contains(claim.Value)));

    private static bool HasKeyScope(ClaimsPrincipal user, string scope) =>
        user.Identities.Any(identity => identity.IsAuthenticated
            && identity.AuthenticationType == AuthConstants.ApiKeyScheme
            && identity.HasClaim(AuthConstants.ScopeClaim, scope));

    private static Task ValidateSession(TokenValidatedContext context, ClerkOptions clerk)
    {
        try
        {
            var encodedPayload = context.SecurityToken switch
            {
                JsonWebToken token => token.EncodedPayload,
                JwtSecurityToken token => token.RawPayload,
                _ => throw new JsonException()
            };
            using var document = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(encodedPayload));
            var payload = document.RootElement;
            var properties = payload.EnumerateObject().ToArray();
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (properties.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length
                || properties.Any(p => p.Name.StartsWith("alizep:", StringComparison.Ordinal))
                || !Integer(payload, "iat", out var issued)
                || !Integer(payload, "nbf", out var notBefore)
                || !Integer(payload, "exp", out var expires)
                || !Integer(payload, "v", out var version) || version != 2
                || issued > now + 5 || expires <= issued || (decimal)expires - issued > 60
                || notBefore > expires
                || !NonemptyString(payload, "sub", out _)
                || !NonemptyString(payload, "azp", out var party)
                || !clerk.AuthorizedParties.Contains(party, StringComparer.Ordinal))
            {
                context.Fail("Invalid Clerk session claims.");
                return Task.CompletedTask;
            }

            if (payload.TryGetProperty("o", out var organisation))
            {
                if (organisation.ValueKind != JsonValueKind.Object
                    || organisation.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count()
                        != organisation.EnumerateObject().Count()
                    || !NonemptyString(organisation, "id", out var id)
                    || !NonemptyString(organisation, "rol", out var role))
                {
                    context.Fail("Invalid Clerk organisation claims.");
                    return Task.CompletedTask;
                }
                var identity = (ClaimsIdentity)context.Principal!.Identity!;
                identity.AddClaim(new Claim(AuthConstants.ClerkOrganisationClaim, id));
                if (role is "admin" or "member")
                    identity.AddClaim(new Claim(AuthConstants.RoleClaim, role));
            }
        }
        catch (Exception exception) when (exception is JsonException or FormatException or InvalidOperationException)
        {
            context.Fail("Invalid Clerk session claims.");
        }
        return Task.CompletedTask;
    }

    private static bool Integer(JsonElement payload, string name, out long value)
    {
        value = 0;
        return payload.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out value);
    }

    private static bool NonemptyString(JsonElement payload, string name, out string value)
    {
        value = "";
        if (!payload.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
            return false;
        value = property.GetString()!;
        return !string.IsNullOrWhiteSpace(value);
    }
}
