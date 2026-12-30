using System.Security.Claims;
using Api.Data;
using Api.Identity;

namespace Api.Organisations;

public sealed record AuditItem(Guid Id, DateTimeOffset RecordedAt, string Action, string ActorId, string TargetId);
public sealed record AuditPage(AuditItem[] Items, Guid? Next);

public static class OrganisationEndpoints
{
    public static void MapOrganisationEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/organisations").WithTags("Organisations");
        group.MapGet("/{organisationId:guid}/audit-events", AuditAsync).WithName("ListAuditEvents")
            .RequireAuthorization(AuthConstants.ClerkAdmin)
            .Produces<AuditPage>().ProducesValidationProblem().ProducesProblem(401)
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(503);
        group.MapPost("/current", CreateAsync).WithName("CreateCurrentOrganisation")
            .RequireAuthorization(AuthConstants.ClerkAdmin)
            .Produces<OrganisationResponse>(201).Produces<OrganisationResponse>()
            .ProducesValidationProblem().ProducesProblem(401).ProducesProblem(403)
            .ProducesProblem(404).ProducesProblem(409).ProducesProblem(503);
        group.MapGet("/current", CurrentAsync).WithName("GetCurrentOrganisation")
            .RequireAuthorization(AuthConstants.ClerkUser, AuthConstants.FinancialRead)
            .Produces<OrganisationResponse>().ProducesProblem(400).ProducesProblem(401)
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(503);
        group.MapGet("/{organisationId:guid}", FindAsync).WithName("GetOrganisation")
            .RequireAuthorization(AuthConstants.FinancialRead)
            .Produces<OrganisationResponse>().ProducesProblem(400).ProducesProblem(401)
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(503);
    }

    private static async Task<IResult> AuditAsync(Guid organisationId, ClaimsPrincipal user, OrganisationAccess access,
        IOrganisationRepository db, CancellationToken ct, Guid? after = null, int limit = 25)
    {
        if (await access.FindAsync(organisationId, user, ct) is null) return Results.NotFound();
        if (limit is < 1 or > 100)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = ["Use a page size from 1 to 100."] });
        var rows = await db.AuditAsync(organisationId, after, limit + 1, ct);
        if (rows is null)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["after"] = ["Use a cursor from this organisation."] });
        return Results.Ok(new AuditPage(rows.Take(limit)
            .Select(x => new AuditItem(x.Id, x.RecordedAt, x.Action, x.ActorId, x.TargetId)).ToArray(),
            rows.Length > limit ? rows[limit - 1].Id : null));
    }

    private static async Task<IResult> CreateAsync(CreateOrganisationRequest request, ClaimsPrincipal user,
        IOrganisationRepository db, ClerkDirectory directory, TimeProvider clock, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.BaseCurrency is not ("XAF" or "NGN" or "USD" or "EUR"))
            errors["baseCurrency"] = ["Use XAF, NGN, USD or EUR."];
        if (string.IsNullOrWhiteSpace(request.TimeZone) || request.TimeZone.Length > 128
            || request.TimeZone != "UTC" && !TimeZoneInfo.TryConvertIanaIdToWindowsId(request.TimeZone, out _))
            errors["timeZone"] = ["Use UTC or a valid IANA timezone."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);
        var clerkId = ClerkId(user);
        if (clerkId is null || !await directory.IsActiveAsync(clerkId, ct))
            return Results.NotFound();
        return await db.WithLifecycleLockAsync<IResult>(clerkId, async () =>
        {
            if (await db.DeletedAsync(clerkId, ct))
                return Results.NotFound();
            return await ProvisionAsync(request, user, db, clock, clerkId, ct);
        }, ct);
    }

    private static async Task<IResult> ProvisionAsync(CreateOrganisationRequest request, ClaimsPrincipal user,
        IOrganisationRepository db, TimeProvider clock, string clerkId, CancellationToken ct)
    {
        var organisation = new Organisation
        {
            ClerkOrganisationId = clerkId, BaseCurrency = request.BaseCurrency,
            TimeZone = request.TimeZone, CreatedAt = clock.GetUtcNow()
        };
        var existing = await db.CreateOrGetExistingAsync(organisation, new AuditEvent
        {
            OrganisationId = organisation.Id, ActorId = "clerk:" + user.FindFirstValue("sub"),
            Action = "organisation.created", TargetId = organisation.Id.ToString(), RecordedAt = organisation.CreatedAt
        }, ct);
        if (existing is not null)
            return Existing(existing, request);
        return Results.Created($"/v1/organisations/{organisation.Id}", ToResponse(organisation));
    }

    private static async Task<IResult> CurrentAsync(ClaimsPrincipal user, IOrganisationRepository db,
        ClerkDirectory directory, CancellationToken ct)
    {
        var clerkId = ClerkId(user);
        if (clerkId is null || !await directory.IsActiveAsync(clerkId, ct))
            return Results.NotFound();
        var organisation = await db.FindByClerkIdAsync(clerkId, ct);
        if (organisation is null)
            return Results.Problem(statusCode: 404, title: "Organisation accounting not configured",
                extensions: new Dictionary<string, object?> { ["code"] = "organisation_not_initialised" });
        return organisation.DisabledAt is null ? Results.Ok(ToResponse(organisation)) : Results.NotFound();
    }

    private static async Task<IResult> FindAsync(Guid organisationId, ClaimsPrincipal user,
        OrganisationAccess access, CancellationToken ct) =>
        await access.FindAsync(organisationId, user, ct) is { } organisation
            ? Results.Ok(ToResponse(organisation)) : Results.NotFound();

    private static string? ClerkId(ClaimsPrincipal actor) => actor.Identities
        .FirstOrDefault(x => x.IsAuthenticated && x.AuthenticationType == AuthConstants.ClerkScheme)
        ?.FindFirst(AuthConstants.ClerkOrganisationClaim)?.Value;

    private static IResult Existing(Organisation existing, CreateOrganisationRequest request) =>
        existing.DisabledAt is not null ? Results.NotFound()
        : existing.BaseCurrency == request.BaseCurrency && existing.TimeZone == request.TimeZone
            ? Results.Ok(ToResponse(existing))
            : Results.Problem(statusCode: 409, title: "Organisation accounting settings already exist",
                extensions: new Dictionary<string, object?> { ["code"] = "organisation_conflict" });

    private static OrganisationResponse ToResponse(Organisation value) =>
        new(value.Id, value.ClerkOrganisationId, value.BaseCurrency, value.TimeZone);
}
