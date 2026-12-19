using System.Security.Claims;
using Api.Data;
using Api.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Api.Organisations;

public static class OrganisationEndpoints
{
    public static void MapOrganisationEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/organisations").WithTags("Organisations");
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

    private static async Task<IResult> CreateAsync(CreateOrganisationRequest request, ClaimsPrincipal user,
        AlizepDbContext db, ClerkDirectory directory, TimeProvider clock, CancellationToken ct)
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
        // A session lock spans the implicit SaveChanges transaction and its rollback recovery.
        // Deletion takes the corresponding transaction lock, including when no local row exists yet.
        await db.Database.OpenConnectionAsync(ct);
        var lockKey = "organisation:" + clerkId;
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_lock(hashtextextended({lockKey}, 0))", ct);
            if (await db.ClerkDeletions.AnyAsync(x => x.ClerkOrganisationId == clerkId, ct))
                return Results.NotFound();
            return await ProvisionAsync(request, user, db, clock, clerkId, ct);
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

    private static async Task<IResult> ProvisionAsync(CreateOrganisationRequest request, ClaimsPrincipal user,
        AlizepDbContext db, TimeProvider clock, string clerkId, CancellationToken ct)
    {
        var existing = await db.Organisations.SingleOrDefaultAsync(x => x.ClerkOrganisationId == clerkId, ct);
        if (existing is not null)
            return Existing(existing, request);
        var organisation = new Organisation
        {
            ClerkOrganisationId = clerkId, BaseCurrency = request.BaseCurrency,
            TimeZone = request.TimeZone, CreatedAt = clock.GetUtcNow()
        };
        db.Organisations.Add(organisation);
        db.AuditEvents.Add(new AuditEvent
        {
            OrganisationId = organisation.Id, ActorId = "clerk:" + user.FindFirstValue("sub"),
            Action = "workspace.created", TargetId = organisation.Id.ToString(), RecordedAt = organisation.CreatedAt
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "UX_Organisations_ClerkOrganisationId"
        })
        {
            db.ChangeTracker.Clear();
            existing = await db.Organisations.SingleAsync(x => x.ClerkOrganisationId == clerkId, ct);
            return Existing(existing, request);
        }
        return Results.Created($"/v1/organisations/{organisation.Id}", ToResponse(organisation));
    }

    private static async Task<IResult> CurrentAsync(ClaimsPrincipal user, AlizepDbContext db,
        ClerkDirectory directory, CancellationToken ct)
    {
        var clerkId = ClerkId(user);
        if (clerkId is null || !await directory.IsActiveAsync(clerkId, ct))
            return Results.NotFound();
        var organisation = await db.Organisations.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ClerkOrganisationId == clerkId, ct);
        if (organisation is null)
            return Results.Problem(statusCode: 404, title: "Workspace not initialised",
                extensions: new Dictionary<string, object?> { ["code"] = "workspace_not_initialised" });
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
            : Results.Problem(statusCode: 409, title: "Workspace settings already exist",
                extensions: new Dictionary<string, object?> { ["code"] = "workspace_conflict" });

    private static OrganisationResponse ToResponse(Organisation value) =>
        new(value.Id, value.ClerkOrganisationId, value.BaseCurrency, value.TimeZone);
}
