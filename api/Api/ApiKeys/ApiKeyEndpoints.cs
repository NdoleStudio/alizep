using System.Security.Claims;
using Api.Data;
using Api.Identity;
using Api.Organisations;
using Microsoft.EntityFrameworkCore;

namespace Api.ApiKeys;

public static class ApiKeyEndpoints
{
    public static void MapApiKeyEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/organisations/{organisationId:guid}/api-keys")
            .WithTags("ApiKeys").RequireAuthorization(AuthConstants.ClerkAdmin);
        group.MapGet("", ListAsync).WithName("ListApiKeys")
            .Produces<ApiKeySummary[]>().ProducesProblem(400).ProducesProblem(401)
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(503);
        group.MapPost("", CreateAsync).WithName("CreateApiKey")
            .Produces<CreatedApiKeyResponse>(201).ProducesValidationProblem().ProducesProblem(401)
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(503);
        group.MapDelete("/{keyId:guid}", RevokeAsync).WithName("RevokeApiKey")
            .Produces(204).ProducesProblem(400).ProducesProblem(401)
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(503);
    }

    private static async Task<IResult> ListAsync(Guid organisationId, ClaimsPrincipal user,
        OrganisationAccess access, AlizepDbContext db, CancellationToken ct)
    {
        if (await access.FindAsync(organisationId, user, ct) is null)
            return Results.NotFound();
        return Results.Ok(await db.ApiKeys.AsNoTracking().Where(x => x.OrganisationId == organisationId)
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id)
            .Select(x => new ApiKeySummary(x.Id, x.Name, x.Scopes, x.CreatedAt, x.RevokedAt)).ToArrayAsync(ct));
    }

    private static Task<IResult> CreateAsync(Guid organisationId, CreateApiKeyRequest request, HttpContext context,
        OrganisationAccess access, AlizepDbContext db, ApiKeyService service, CancellationToken ct) =>
        MutateAsync(organisationId, context.User, access, db, async () =>
        {
            var errors = request.Validate();
            if (errors.Count > 0)
                return Results.ValidationProblem(errors);
            var created = await service.CreateAsync(organisationId, request, ActorId(context.User), ct);
            context.Response.Headers.CacheControl = "no-store";
            return Results.Created($"/v1/organisations/{organisationId}/api-keys/{created.Key.Id}", created);
        }, ct);

    private static Task<IResult> RevokeAsync(Guid organisationId, Guid keyId, ClaimsPrincipal user,
        OrganisationAccess access, AlizepDbContext db, ApiKeyService service, CancellationToken ct) =>
        MutateAsync(organisationId, user, access, db, async () =>
            await service.RevokeAsync(organisationId, keyId, ActorId(user), ct)
                ? Results.NoContent() : Results.NotFound(), ct);

    private static async Task<IResult> MutateAsync(Guid organisationId, ClaimsPrincipal user,
        OrganisationAccess access, AlizepDbContext db, Func<Task<IResult>> mutate, CancellationToken ct)
    {
        if (await access.FindAsync(organisationId, user, ct) is not { } organisation)
            return Results.NotFound();
        // Match onboarding's session lock: deletion cannot overtake a key mutation and its audit.
        await db.Database.OpenConnectionAsync(ct);
        var lockKey = "organisation:" + organisation.ClerkOrganisationId;
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_lock(hashtextextended({lockKey}, 0))", ct);
            return await access.FindAsync(organisationId, user, ct) is null
                ? Results.NotFound() : await mutate();
        }
        finally
        {
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_unlock(hashtextextended({lockKey}, 0))", CancellationToken.None);
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }
    }

    private static string ActorId(ClaimsPrincipal user) => "clerk:" + user.Identities
        .First(x => x.IsAuthenticated && x.AuthenticationType == AuthConstants.ClerkScheme)
        .FindFirst("sub")!.Value;
}
