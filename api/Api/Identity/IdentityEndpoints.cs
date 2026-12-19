using System.Security.Claims;

namespace Api.Identity;

public sealed record MeResponse(string ClerkUserId, string? ActiveClerkOrganisationId, string? Role);

public static class IdentityEndpoints
{
    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/v1/me", (ClaimsPrincipal user) => new MeResponse(
                user.FindFirstValue("sub")!,
                user.FindFirstValue(AuthConstants.ClerkOrganisationClaim),
                user.FindFirstValue(AuthConstants.RoleClaim)))
            .RequireAuthorization(AuthConstants.ClerkUser).WithName("GetMe").WithTags("Identity")
            .ProducesProblem(400).ProducesProblem(401);
        return endpoints;
    }
}
